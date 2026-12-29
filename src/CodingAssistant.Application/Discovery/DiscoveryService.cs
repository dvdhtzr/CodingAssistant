using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Projects;
using CodingAssistant.Application.Skills;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Discovery;

public sealed record InterviewTurnRequest(int ExpectedSequence, string? Message, string? Model, SkillUseRequest? Skill = null);

/// <summary>The owner may choose another installed model to draft with; the interview's model is unchanged.</summary>
public sealed record DraftSpecificationRequest(int ExpectedSequence, string? Model = null, SkillUseRequest? Skill = null);

public sealed record ApproveSpecificationRequest(int Version, string? Sha256);

/// <summary>Owner of the interview tables. Changes are saved with their activity in one transaction.</summary>
public interface IInterviewStore
{
    Task<Interview> LoadAsync(ProjectId projectId, CancellationToken cancellation);

    /// <summary>Loads the interview, applies <paramref name="change"/>, and saves it with the returned activity.</summary>
    Task<T> UpdateAsync<T>(ProjectId projectId, Func<Interview, (T Result, IReadOnlyList<ActivityEvent> Activity)> change,
        CancellationToken cancellation);

    Task<T> UpdateCoordinatedAsync<T>(ProjectId projectId, CoordinationPlanningInvocation invocation,
        Func<Interview, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation) =>
        throw new DomainException(ErrorCode.DelegationNotAuthorized);

    Task<T> UpdateWithRoleKnowledgeAsync<T>(ProjectId projectId, RoleKnowledgeEvidence evidence,
        Func<Interview, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation) =>
        throw new DomainException(ErrorCode.DelegationNotAuthorized);
}

/// <summary>
/// Product discovery use cases: interview turns, specification drafts and approval (v1 interview
/// endpoints and <c>InterviewStore</c>). Model calls happen outside any database transaction, and the
/// result is saved only if the interview has not moved on meanwhile.
/// </summary>
public sealed class DiscoveryService(
    ProjectService projects,
    IInterviewStore interviews,
    IProductOwner productOwner,
    IModelCatalog catalog,
    ModelDefaults defaults,
    SkillService skills,
    IActivityNotifier notifier,
    TimeProvider clock,
    ICoordinationPlanningWake? coordinationWake = null)
{
    public const string SkillName = "requirements-discovery";

    public async Task<Interview> ReadAsync(ProjectId projectId, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        return await interviews.LoadAsync(projectId, cancellation);
    }

    public async Task<Interview> TurnAsync(ProjectId projectId, InterviewTurnRequest request, CancellationToken cancellation)
    {
        var project = await projects.GetAsync(projectId, cancellation);
        var interview = await interviews.LoadAsync(projectId, cancellation);
        var productOwnerModel = defaults.ForRole(AgentRole.ProductOwner);
        var model = interview.PrepareTurn(request.ExpectedSequence, request.Message, request.Model, productOwnerModel);

        if (!defaults.AllowFixtureProjectChoices && model != productOwnerModel)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var observation = new OrdinaryArtifactObservation();
        InterviewReply reply;
        if (interview.NextTurnIsFinalAnswer)
        {
            // The final answer is saved and acknowledged without asking the model another question.
            reply = request.Skill is null
                ? InterviewText.FinalAnswerAcknowledgement
                : throw new DomainException(ErrorCode.SkillScopeDenied);
        }
        else
        {
            await RequireInstalledAsync(model, cancellation);
            var context = interview.TurnContext(request.Message, clock.GetUtcNow());
            reply = await WithSkillAsync(projectId, request.Skill, "interview-turn", request.ExpectedSequence, project.Objective,
                model, context, instructions =>
                {
                    var agentRequest = new ProductOwnerRequest(projectId, model,
                        project.Objective, context, $"interview:{interview.LastSequence + 1}", instructions)
                    {
                        ArtifactObservation = observation,
                    };
                    return productOwner.AskAsync(agentRequest, cancellation);
                },
                cancellation);
        }

        await interviews.UpdateAsync(projectId, current =>
        {
            var now = clock.GetUtcNow();
            current.CommitTurn(request.ExpectedSequence, request.Message, model, reply, now);
            var saved = current.Messages[^1];
            return (true, observation.Receipts("InterviewMessage", projectId.Value, saved.Sequence,
                () => CanonicalJson.Hash(new { saved.Sequence, saved.Content, saved.ChoiceKind, saved.ChoiceOptionsJson }).Value, now));
        }, cancellation);
        if (coordinationWake is not null)
        {
            await coordinationWake.AfterCommitAsync(projectId);
        }
        return await interviews.LoadAsync(projectId, cancellation);
    }

    public Task<Interview> DraftAsync(ProjectId projectId, DraftSpecificationRequest request,
        CancellationToken cancellation) => DraftCoreAsync(projectId, request, null, cancellation);

    internal Task<Interview> DraftCoordinatedAsync(ProjectId projectId, CoordinationPlanningInvocation invocation,
        CancellationToken cancellation) => DraftCoreAsync(projectId,
        new(invocation.Input.InterviewSequence, invocation.Input.Model), invocation, cancellation);

    private async Task<Interview> DraftCoreAsync(ProjectId projectId, DraftSpecificationRequest request,
        CoordinationPlanningInvocation? invocation, CancellationToken cancellation)
    {
        if (invocation is not null)
        {
            if (invocation.Input.Operation != CoordinationOperation.DraftSpecification ||
                invocation.Job.ProjectId != projectId || request.Skill is not null)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            await invocation.RequireCurrentAsync(cancellation);
        }

        var project = await projects.GetAsync(projectId, cancellation);
        var interview = await interviews.LoadAsync(projectId, cancellation);
        var model = interview.PrepareDraft(request.ExpectedSequence, request.Model);
        if (!defaults.AllowFixtureProjectChoices && model != defaults.ForRole(AgentRole.ProductOwner))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await RequireInstalledAsync(model, cancellation);

        var observation = new OrdinaryArtifactObservation();
        var content = await WithSkillAsync(projectId, request.Skill, "specification-draft", request.ExpectedSequence,
            project.Objective, model, interview.Messages, instructions =>
            {
                var agentRequest = new ProductOwnerRequest(projectId, model, project.Objective, interview.Messages,
                    $"specification:{(interview.LatestSpecification?.Version ?? 0) + 1}", instructions)
                {
                    ArtifactObservation = observation,
                    Coordination = invocation,
                };
                return productOwner.DraftSpecificationAsync(agentRequest, cancellation);
            },
            cancellation);

        (Specification Result, IReadOnlyList<ActivityEvent> Activity) Save(Interview current)
        {
            var now = clock.GetUtcNow();
            var saved = current.CommitDraft(request.ExpectedSequence, model, content, now);
            return (saved, observation.Receipts("Specification", saved.Sha256, saved.Version, () => saved.Sha256, now));
        }

        if (invocation is null)
        {
            await interviews.UpdateAsync(projectId, Save, cancellation);
        }
        else
        {
            await invocation.RequireCurrentAsync(cancellation);
            await interviews.UpdateCoordinatedAsync(projectId, invocation, Save, cancellation);
        }
        return await interviews.LoadAsync(projectId, cancellation);
    }

    /// <summary>Approves the exact latest specification and hands it to the Solution Architect.</summary>
    public async Task<Interview> ApproveAsync(ProjectId projectId, ApproveSpecificationRequest request,
        CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        var handedOff = await interviews.UpdateAsync(projectId, current =>
        {
            var now = clock.GetUtcNow();
            if (!current.Approve(request.Version, request.Sha256, now))
            {
                return (false, (IReadOnlyList<ActivityEvent>)[]);
            }

            var approved = current.ApprovedSpecification!;
            var handoff = ActivityEvent.Create(projectId, "SpecificationHandoff", now, new ActivityDetails(
                ActivityActor.ProductOwner, ActivityActor.SolutionArchitect, "Specification", approved.Sha256,
                approved.Version, Model: approved.Model));
            return (true, [handoff]);
        }, cancellation);
        if (handedOff)
        {
            await notifier.NotifyAsync(projectId, CancellationToken.None);
        }

        if (coordinationWake is not null)
        {
            await coordinationWake.AfterCommitAsync(projectId);
        }

        return await interviews.LoadAsync(projectId, cancellation);
    }

    private Task<T> WithSkillAsync<T>(ProjectId projectId, SkillUseRequest? skill, string operation,
        int expectedSequence, string objective, string model, IReadOnlyList<InterviewMessage> context,
        Func<string?, Task<T>> call, CancellationToken cancellation) =>
        skills.RunAsync(projectId, skill, SkillName, AgentRole.ProductOwner, operation, () => CanonicalJson.Hash(new
        {
            projectId = projectId.Value,
            operation,
            expectedSequence,
            objective,
            model,
            messages = context.Select(m => new { m.Sequence, speaker = m.Speaker.ToString(), m.Content, m.Choice }),
        }), model, call, cancellation);

    private async Task RequireInstalledAsync(string model, CancellationToken cancellation)
    {
        if (!(await catalog.ListAsync(cancellation)).Contains(model, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.ModelNotInstalled);
        }
    }
}

/// <summary>The model the planning roles inherit: the latest specification's model, else the interview's.</summary>
internal sealed class DiscoveryInheritedModels(IInterviewStore interviews) : IInheritedModelSource
{
    public async Task<(string? Interview, string? Inherited)> GetAsync(ProjectId projectId, CancellationToken cancellation)
    {
        var interview = await interviews.LoadAsync(projectId, cancellation);
        var pinned = interview.Session?.Model;
        return (pinned, interview.LatestSpecification?.Model ?? pinned);
    }
}
