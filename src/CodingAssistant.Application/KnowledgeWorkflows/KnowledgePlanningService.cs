using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Discovery;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Planning;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.KnowledgeWorkflows;

/// <summary>Explicit knowledge-assisted variants of existing discovery draft and planning proposal operations.
/// Canonical saves and all existing approval steps remain in force. No generic agent endpoint.</summary>
public sealed class KnowledgePlanningService(ProjectService projects, IInterviewStore interviews,
    IPlanningStore planning, KnowledgeRetrievalService retrieval, RoleModelService roles, IModelCatalog catalog,
    ModelDefaults defaults, IRoleKnowledgePlanningAgent agent, IActivityNotifier notifier, TimeProvider clock)
{
    public async Task<RoleWorkKnowledgePreview> PreviewRequirementsAsync(ProjectId projectId,
        KnowledgeRequirementsRequest request, CancellationToken cancellation)
    {
        var (preview, _, _) = await PrepareRequirementsAsync(projectId, request, cancellation);
        return preview;
    }

    public async Task<Interview> DraftAsync(ProjectId projectId, KnowledgeRequirementsRequest request,
        CancellationToken cancellation)
    {
        var (preview, objective, interview) = await PrepareRequirementsAsync(projectId, request, cancellation);
        RequireConfirmation(request.Confirmation, preview);
        var searchRequest = RequirementsSearch(request, preview.Search.Confirmation);
        var targetDigest = (await projects.GetAsync(projectId, cancellation)).LanguageTargetDigest;
        var search = await retrieval.SearchRoleAsync(projectId, preview.Scope, searchRequest, RequireCurrentAsync, cancellation);
        var context = new RoleKnowledgeContext(projectId, preview.Scope, searchRequest, preview.Search, search,
            "role-knowledge:" + HexId.New())
        {
            TargetDigest = targetDigest,
        };
        _ = context.Digest();
        await RequireCurrentAsync(cancellation);
        var reply = await agent.DraftAsync(new ProductOwnerRequest(projectId, preview.Scope.Model, objective,
            interview.Messages, context.ReferenceId), context, RequireCurrentAsync, cancellation);
        await RequireCurrentAsync(cancellation);
        var evidence = Evidence(context, reply.Receipt);
        _ = await interviews.UpdateWithRoleKnowledgeAsync(projectId, evidence, current =>
        {
            if (RoleKnowledgeWorkIdentity.Requirements(projectId, objective, current, preview.Scope.Model) != preview.Scope.WorkSha256)
            {
                throw new DomainException(ErrorCode.StaleInterview);
            }

            var now = clock.GetUtcNow();
            var saved = current.CommitDraft(request.ExpectedSequence, preview.Scope.Model, reply.Value, now);
            return (saved, evidence.Activities("Specification", saved.Sha256, now));
        }, cancellation);
        await notifier.NotifyAsync(projectId, CancellationToken.None);
        return await interviews.LoadAsync(projectId, cancellation);

        async Task RequireCurrentAsync(CancellationToken token)
        {
            if ((await projects.GetAsync(projectId, token)).LanguageTargetDigest != targetDigest)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
            if (await PreviewRequirementsAsync(projectId, request, token) != preview)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }
    }

    public async Task<RoleWorkKnowledgePreview> PreviewPlanAsync(ProjectId projectId, KnowledgePlanRequest request,
        CancellationToken cancellation)
    {
        var (preview, _, _) = await PreparePlanAsync(projectId, request, cancellation);
        return preview;
    }

    public async Task<ImplementationPlan> PlanAsync(ProjectId projectId, KnowledgePlanRequest request,
        CancellationToken cancellation)
    {
        var (preview, objective, state) = await PreparePlanAsync(projectId, request, cancellation);
        RequireConfirmation(request.Confirmation, preview);
        var searchRequest = PlanSearch(request, preview.Search.Confirmation);
        var targetDigest = (await projects.GetAsync(projectId, cancellation)).LanguageTargetDigest;
        var search = await retrieval.SearchRoleAsync(projectId, preview.Scope, searchRequest, RequireCurrentAsync, cancellation);
        var context = new RoleKnowledgeContext(projectId, preview.Scope, searchRequest, preview.Search, search,
            "role-knowledge:" + HexId.New())
        {
            TargetDigest = targetDigest,
        };
        _ = context.Digest();
        await RequireCurrentAsync(cancellation);
        var reply = await agent.PlanAsync(new TechnicalLeadRequest(projectId, preview.Scope.Model, objective,
            state.Specification!.Content, state.Architecture, context.ReferenceId), context, RequireCurrentAsync, cancellation);
        await RequireCurrentAsync(cancellation);
        var evidence = Evidence(context, reply.Receipt);
        var plan = await planning.UpdateWithRoleKnowledgeAsync(projectId, evidence, current =>
        {
            _ = current.RequireBinding(request.SpecificationVersion, request.SpecificationSha256, request.ArchitectureSha256);
            current.RequirePlanRevision(request.ExpectedRevision);
            var now = clock.GetUtcNow();
            var saved = current.ProposePlan(request.ExpectedRevision, request.SpecificationVersion, request.SpecificationSha256,
                request.ArchitectureSha256, preview.Scope.Model, reply.Value, now);
            var events = new List<ActivityEvent>
            {
                ActivityEvent.Create(projectId, "PlanProposed", now, new ActivityDetails(ActivityActor.TechnicalLead,
                    ActivityActor.HumanOwner, "ImplementationPlan", saved.PlanSha256, saved.Revision, Model: preview.Scope.Model)),
            };
            events.AddRange(evidence.Activities("ImplementationPlan", saved.PlanSha256, now));
            return (saved, (IReadOnlyList<ActivityEvent>)events);
        }, cancellation);
        await notifier.NotifyAsync(projectId, CancellationToken.None);
        return plan;

        async Task RequireCurrentAsync(CancellationToken token)
        {
            if ((await projects.GetAsync(projectId, token)).LanguageTargetDigest != targetDigest)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
            if (await PreviewPlanAsync(projectId, request, token) != preview)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }
    }

    private async Task<(RoleWorkKnowledgePreview Preview, string Objective, Interview Interview)> PrepareRequirementsAsync(
        ProjectId projectId, KnowledgeRequirementsRequest request, CancellationToken cancellation)
    {
        var project = await projects.GetAsync(projectId, cancellation);
        var interview = await interviews.LoadAsync(projectId, cancellation);
        var model = interview.PrepareDraft(request.ExpectedSequence, request.Model);
        if (!defaults.AllowFixtureProjectChoices && model != defaults.ForRole(AgentRole.ProductOwner))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var digest = await DigestAsync(model, cancellation);
        var scope = new RoleKnowledgeScope(AgentRole.ProductOwner, KnowledgePurpose.Requirements,
            RoleKnowledgeWorkIdentity.Requirements(projectId, project.Objective, interview, model), model, digest);
        var search = await retrieval.PreviewRoleAsync(projectId, scope, RequirementsSearch(request, null), cancellation);
        return (new(scope, search), project.Objective, interview);
    }

    private async Task<(RoleWorkKnowledgePreview Preview, string Objective, PlanningState State)> PreparePlanAsync(
        ProjectId projectId, KnowledgePlanRequest request, CancellationToken cancellation)
    {
        var project = await projects.GetAsync(projectId, cancellation);
        var state = await planning.LoadAsync(projectId, cancellation);
        _ = state.RequireBinding(request.SpecificationVersion, request.SpecificationSha256, request.ArchitectureSha256);
        state.RequirePlanRevision(request.ExpectedRevision);
        var model = await roles.InstalledAsync(projectId, AgentRole.TechnicalLead, cancellation);
        var digest = await DigestAsync(model, cancellation);
        var scope = new RoleKnowledgeScope(AgentRole.TechnicalLead, KnowledgePurpose.Planning,
            RoleKnowledgeWorkIdentity.Plan(projectId, project.Objective, request, model), model, digest);
        var search = await retrieval.PreviewRoleAsync(projectId, scope, PlanSearch(request, null), cancellation);
        return (new(scope, search), project.Objective, state);
    }

    private async Task<string> DigestAsync(string model, CancellationToken cancellation)
    {
        var digest = await catalog.DigestAsync(model, cancellation);
        return Sha256Hex.IsValid(digest) ? digest! : throw new DomainException(ErrorCode.LocalModelUnavailable);
    }

    private static void RequireConfirmation(string? confirmation, RoleWorkKnowledgePreview preview)
    {
        if (confirmation != preview.Search.Confirmation)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }
    }

    private static RoleKnowledgeEvidence Evidence(RoleKnowledgeContext context, AcceptedAgentReply receipt)
    {
        if (receipt.ModelDigest != context.Scope.ModelDigest || receipt.ResponseSha256 != Sha256Hex.Of(receipt.Text).Value)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return new(context, receipt.LeaseId, receipt.ResponseSha256);
    }

    private static KnowledgeSearchRequest RequirementsSearch(KnowledgeRequirementsRequest request, string? confirmation) =>
        new(request.Query, request.Sources, confirmation, 2);

    private static KnowledgeSearchRequest PlanSearch(KnowledgePlanRequest request, string? confirmation) =>
        new(request.Query, request.Sources, confirmation, 4);
}
