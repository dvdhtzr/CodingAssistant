using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Projects;
using CodingAssistant.Application.Skills;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Planning;

/// <summary>
/// Architecture decisions and implementation plans (v1 <c>ArchitectureDecisionStore</c>,
/// <c>ImplementationPlanStore</c> and their endpoints). Approvals are planning only, never
/// execution consent. Model calls happen outside any transaction; the result is saved only if the
/// specification, architecture and revision are still the ones the caller named.
/// </summary>
public sealed class PlanningService(
    ProjectService projects,
    IPlanningStore store,
    ISolutionArchitect architect,
    ITechnicalLead technicalLead,
    RoleModelService roleModels,
    SkillService skills,
    IActivityNotifier notifier,
    TimeProvider clock,
    ICoordinationPlanningWake? coordinationWake = null)
{
    public const int SchemaVersion = 1;

    public const string ArchitectureSkill = "architecture-tradeoffs";

    public async Task<PlanningState> ReadAsync(ProjectId projectId, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        return await store.LoadAsync(projectId, cancellation);
    }

    /// <summary>Asks the Solution Architect for a proposal and saves it for the owner to review.</summary>
    public Task<ArchitectureDecision> RecommendAsync(ProjectId projectId, RecommendArchitectureRequest request,
        CancellationToken cancellation) => RecommendCoreAsync(projectId, request, null, cancellation);

    internal Task<ArchitectureDecision> RecommendCoordinatedAsync(ProjectId projectId, CoordinationPlanningInvocation invocation,
        CancellationToken cancellation) => RecommendCoreAsync(projectId, new(SchemaVersion,
        invocation.Input.SpecificationVersion, invocation.Input.SpecificationSha256, invocation.Input.Topic,
        invocation.Input.ExpectedRevision), invocation, cancellation);

    private async Task<ArchitectureDecision> RecommendCoreAsync(ProjectId projectId, RecommendArchitectureRequest request,
        CoordinationPlanningInvocation? invocation, CancellationToken cancellation)
    {
        if (invocation is not null)
        {
            if (invocation.Job.ProjectId != projectId || request.Skill is not null ||
                invocation.Input.Operation is not (CoordinationOperation.RecommendTechnologyStack or CoordinationOperation.RecommendArchitectureStyle))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            await invocation.RequireCurrentAsync(cancellation);
        }

        if (request.SchemaVersion != SchemaVersion || !ArchitectureDecision.IsTopic(request.Topic) || request.ExpectedRevision < 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var project = await projects.GetAsync(projectId, cancellation);
        var state = await store.LoadAsync(projectId, cancellation);
        var specification = state.RequireApprovedSpecification(request.SpecificationVersion, request.SpecificationSha256);
        state.RequireDecisionRevision(request.Topic!, request.ExpectedRevision);
        var model = await roleModels.InstalledAsync(projectId, AgentRole.SolutionArchitect, cancellation);

        var observation = new OrdinaryArtifactObservation();
        var recommendation = await skills.RunAsync(projectId, request.Skill, ArchitectureSkill, AgentRole.SolutionArchitect,
            "architecture-recommendation", () => CanonicalJson.Hash(new
            {
                projectId = projectId.Value,
                topic = request.Topic,
                expectedRevision = request.ExpectedRevision,
                specificationVersion = specification.Version,
                specificationSha256 = specification.Sha256,
                objective = project.Objective,
                model,
            }), model, instructions =>
            {
                var agentRequest = new SolutionArchitectRequest(projectId, model, request.Topic!,
                    project.Objective, specification.Content, $"architecture:{request.Topic}:{request.ExpectedRevision + 1}",
                    instructions)
                {
                    ArtifactObservation = observation,
                    Coordination = invocation,
                };
                return architect.RecommendAsync(agentRequest, cancellation);
            }, cancellation);

        var proposal = new ArchitectureProposal(request.Topic, request.ExpectedRevision, request.SpecificationVersion,
            request.SpecificationSha256, recommendation.RecommendedOptionId, recommendation.Rationale, recommendation.Options);
        (ArchitectureDecision Result, IReadOnlyList<ActivityEvent> Activity) Save(PlanningState current)
        {
            var now = clock.GetUtcNow();
            var saved = current.ProposeDecision(proposal, ErrorCode.ModelOutputRejected, now);
            var handoff = ActivityEvent.Create(projectId, "ArchitectureProposalSaved", now, new ActivityDetails(
                ActivityActor.SolutionArchitect, ActivityActor.HumanOwner, "ArchitectureDecision", saved.ProposalSha256,
                saved.Revision, Model: model));
            return (saved, observation.With(handoff, "ArchitectureDecision", saved.ProposalSha256, saved.Revision,
                () => saved.ProposalSha256, now));
        }

        var decision = invocation is null
            ? await store.UpdateAsync(projectId, ErrorCode.StaleDecision, Save, cancellation)
            : await SaveCoordinatedAsync(projectId, ErrorCode.StaleDecision, invocation, Save, cancellation);
        await notifier.NotifyAsync(projectId, CancellationToken.None);
        return decision;
    }

    /// <summary>Saves an owner-written proposal (no model, no handoff).</summary>
    public async Task<ArchitectureDecision> ProposeAsync(ProjectId projectId, ProposeArchitectureRequest request,
        CancellationToken cancellation)
    {
        if (request.SchemaVersion != SchemaVersion)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        _ = await projects.GetAsync(projectId, cancellation);
        var proposal = new ArchitectureProposal(request.Topic, request.ExpectedRevision, request.SpecificationVersion,
            request.SpecificationSha256, request.RecommendedOptionId, request.Rationale, request.Options);
        return await store.UpdateAsync(projectId, ErrorCode.StaleDecision, current =>
            (current.ProposeDecision(proposal, ErrorCode.InvalidInput, clock.GetUtcNow()), (IReadOnlyList<ActivityEvent>)[]),
            cancellation);
    }

    public async Task<ArchitectureDecision> ReviewAsync(ProjectId projectId, string topic, ReviewArchitectureRequest request,
        CancellationToken cancellation)
    {
        if (request.SchemaVersion != SchemaVersion)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        _ = await projects.GetAsync(projectId, cancellation);
        var reviewed = await store.UpdateAsync(projectId, ErrorCode.StaleDecision, current =>
            (current.ReviewDecision(topic, request.ExpectedRevision, request.ProposalSha256, request.Action,
                request.SelectedOptionId, request.Confirmation, clock.GetUtcNow()), (IReadOnlyList<ActivityEvent>)[]),
            cancellation);
        if (coordinationWake is not null)
        {
            await coordinationWake.AfterCommitAsync(projectId);
        }
        return reviewed;
    }

    /// <summary>Asks the Technical Lead for a plan bound to the current approvals and saves it for review.</summary>
    public Task<ImplementationPlan> GeneratePlanAsync(ProjectId projectId, GeneratePlanRequest request,
        CancellationToken cancellation) => GeneratePlanCoreAsync(projectId, request, null, cancellation);

    internal Task<ImplementationPlan> GeneratePlanCoordinatedAsync(ProjectId projectId, CoordinationPlanningInvocation invocation,
        CancellationToken cancellation) => GeneratePlanCoreAsync(projectId, new(SchemaVersion,
        invocation.Input.SpecificationVersion, invocation.Input.SpecificationSha256, invocation.Input.ArchitectureSha256,
        invocation.Input.ExpectedRevision), invocation, cancellation);

    private async Task<ImplementationPlan> GeneratePlanCoreAsync(ProjectId projectId, GeneratePlanRequest request,
        CoordinationPlanningInvocation? invocation, CancellationToken cancellation)
    {
        if (invocation is not null)
        {
            if (invocation.Job.ProjectId != projectId || invocation.Input.Operation != CoordinationOperation.DraftPlan)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            await invocation.RequireCurrentAsync(cancellation);
        }

        if (request.SchemaVersion != SchemaVersion || request.ExpectedRevision < 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var project = await projects.GetAsync(projectId, cancellation);
        var state = await store.LoadAsync(projectId, cancellation);
        var binding = state.RequireBinding(request.SpecificationVersion, request.SpecificationSha256, request.ArchitectureSha256);
        state.RequirePlanRevision(request.ExpectedRevision);
        var model = await roleModels.InstalledAsync(projectId, AgentRole.TechnicalLead, cancellation);

        var observation = new OrdinaryArtifactObservation();
        var outline = await technicalLead.PlanAsync(new TechnicalLeadRequest(projectId, model, project.Objective,
            state.Specification!.Content, binding, $"plan:{request.ExpectedRevision + 1}")
        {
            ArtifactObservation = observation,
            Coordination = invocation,
        }, cancellation);

        (ImplementationPlan Result, IReadOnlyList<ActivityEvent> Activity) Save(PlanningState current)
        {
            var now = clock.GetUtcNow();
            var saved = current.ProposePlan(request.ExpectedRevision, request.SpecificationVersion, request.SpecificationSha256,
                request.ArchitectureSha256, model, outline, now);
            var proposed = ActivityEvent.Create(projectId, "PlanProposed", now, new ActivityDetails(ActivityActor.TechnicalLead,
                ActivityActor.HumanOwner, "ImplementationPlan", saved.PlanSha256, saved.Revision, Model: model));
            return (saved, observation.With(proposed, "ImplementationPlan", saved.PlanSha256, saved.Revision,
                () => saved.PlanSha256, now));
        }

        var plan = invocation is null
            ? await store.UpdateAsync(projectId, ErrorCode.StaleImplementationPlan, Save, cancellation)
            : await SaveCoordinatedAsync(projectId, ErrorCode.StaleImplementationPlan, invocation, Save, cancellation);
        await notifier.NotifyAsync(projectId, CancellationToken.None);
        return plan;
    }

    private async Task<T> SaveCoordinatedAsync<T>(ProjectId projectId, ErrorCode conflict,
        CoordinationPlanningInvocation invocation,
        Func<PlanningState, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation)
    {
        await invocation.RequireCurrentAsync(cancellation);
        return await store.UpdateCoordinatedAsync(projectId, conflict, invocation, change, cancellation);
    }

    public async Task<ImplementationPlan> ApprovePlanAsync(ProjectId projectId, ApprovePlanRequest request,
        CancellationToken cancellation)
    {
        if (request.SchemaVersion != SchemaVersion)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        _ = await projects.GetAsync(projectId, cancellation);
        var plan = await store.UpdateAsync(projectId, ErrorCode.StaleImplementationPlan, current =>
        {
            var now = clock.GetUtcNow();
            var approved = current.ApprovePlan(request.ExpectedRevision, request.PlanSha256, request.Confirmation, now);
            var handoff = ActivityEvent.Create(projectId, "PlanApproved", now, new ActivityDetails(ActivityActor.HumanOwner,
                ActivityActor.TechnicalLead, "ImplementationPlan", approved.PlanSha256, approved.Revision));
            return (approved, (IReadOnlyList<ActivityEvent>)[handoff]);
        }, cancellation);
        await notifier.NotifyAsync(projectId, CancellationToken.None);
        if (coordinationWake is not null)
        {
            await coordinationWake.AfterCommitAsync(projectId);
        }
        return plan;
    }
}
