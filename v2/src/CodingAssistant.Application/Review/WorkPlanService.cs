using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Review;

/// <summary>The current operational graph with the approved binding it is checked against.</summary>
public sealed record WorkPlanSnapshot(WorkPlanGraph Graph, string PlanSha256, string SourceSha256, DelegationState Delegations);

/// <summary>
/// A Technical Lead reply with the exact delegation and binding it was produced under. Internal: the reply only ever
/// comes from the Technical Lead call in <see cref="WorkPlanService.ProposeAndApplyAsync"/>, never from a caller.
/// </summary>
internal sealed record ReorganizeWorkPlanRequest(string ReplyJson, int PolicyRevision, string PolicySha256,
    string ExpectedSourceSha256, string ExpectedPlanSha256, string? Model = null)
{
    public OrdinaryArtifactObservation? ArtifactObservation { get; init; }
}

/// <summary>The Technical Lead that proposes a reorganization. It returns reply text only; the application validates and applies it.</summary>
public interface ITechnicalLeadReorganizer
{
    Task<string> ProposeAsync(TechnicalLeadReorganizationRequest request, CancellationToken cancellation);
}

/// <summary>The host-supplied inputs for one Technical Lead reorganization call.</summary>
public sealed record TechnicalLeadReorganizationRequest(ProjectId ProjectId, string Model, WorkPlanGraph Graph, string ReferenceId)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public OrdinaryArtifactObservation? ArtifactObservation { get; init; }
}

/// <summary>
/// A reorganization proposal under the delegation and binding it is checked against; no reply text. The model is the
/// project's installed Technical Lead model, resolved by the host before this request is made, never taken from a caller.
/// </summary>
public sealed record ProposeWorkPlanRequest(string Model, int PolicyRevision, string PolicySha256, string ExpectedSourceSha256,
    string ExpectedPlanSha256);

/// <summary>
/// Reads the current graph of the approved plan and appends one revision to it. A graph belongs to exactly one approved
/// plan: a newly approved plan starts again at revision 0. Revision concurrency is enforced by the store.
/// </summary>
public interface IWorkPlanStore
{
    /// <summary>The current graph of the latest plan, refused as INVALID_STATE unless that plan is approved.</summary>
    Task<WorkPlanSnapshot> CurrentAsync(ProjectId project, CancellationToken cancellation);

    /// <summary>Appends a revision under the given plan, refused as STALE_IMPLEMENTATION_PLAN unless it is still the approved plan.</summary>
    Task AppendAsync(ProjectId project, string planSha256, WorkPlanGraph graph, CancellationToken cancellation);

    Task AppendObservedAsync(ProjectId project, string planSha256, WorkPlanGraph graph, ActivityEvent? observation,
        CancellationToken cancellation) => AppendAsync(project, planSha256, graph, cancellation);
}

/// <summary>
/// Applies a Technical Lead reorganization only under a current ScheduleWork delegation, against the exact approved
/// plan and source. Every refusal happens before the append, so nothing is written. Takes no model dependency.
/// </summary>
public sealed class WorkPlanService(IWorkPlanStore store, ITechnicalLeadReorganizer reorganizer, IActivityWriter activity,
    IActivityNotifier notifier, TimeProvider clock)
{
    public const string RevisedKind = "WorkPlanRevised";

    /// <summary>
    /// Asks the Technical Lead for a reorganization of the current graph, then applies it through the same gates as
    /// <see cref="ReorganizeAsync"/>. The delegation, plan and source are checked before any model call.
    /// </summary>
    public async Task<WorkPlanGraph> ProposeAndApplyAsync(ProjectId project, ProposeWorkPlanRequest request, CancellationToken cancellation)
    {
        var snapshot = await store.CurrentAsync(project, cancellation);
        snapshot.Delegations.Authorize(AgentRole.TechnicalLead, DelegatedOperation.ScheduleWork, request.PolicyRevision,
            request.PolicySha256);
        if (snapshot.PlanSha256 != request.ExpectedPlanSha256)
        {
            throw new DomainException(ErrorCode.StaleDelegationPolicy);
        }

        if (snapshot.SourceSha256 != request.ExpectedSourceSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var observation = new OrdinaryArtifactObservation();
        var proposal = new TechnicalLeadReorganizationRequest(project, request.Model, snapshot.Graph,
            "work-plan:" + snapshot.Graph.Revision)
        {
            ArtifactObservation = observation,
        };
        var reply = await reorganizer.ProposeAsync(proposal, cancellation);
        return await ReorganizeAsync(project, new ReorganizeWorkPlanRequest(reply, request.PolicyRevision,
            request.PolicySha256, request.ExpectedSourceSha256, request.ExpectedPlanSha256, request.Model)
        {
            ArtifactObservation = observation,
        }, cancellation);
    }

    /// <summary>Validates and applies a Technical Lead reply. Internal so that no caller can supply the reply text.</summary>
    internal async Task<WorkPlanGraph> ReorganizeAsync(ProjectId project, ReorganizeWorkPlanRequest request,
        CancellationToken cancellation)
    {
        var snapshot = await store.CurrentAsync(project, cancellation);
        snapshot.Delegations.Authorize(AgentRole.TechnicalLead, DelegatedOperation.ScheduleWork, request.PolicyRevision,
            request.PolicySha256);
        if (snapshot.PlanSha256 != request.ExpectedPlanSha256)
        {
            throw new DomainException(ErrorCode.StaleDelegationPolicy);
        }

        if (snapshot.SourceSha256 != request.ExpectedSourceSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var reorganization = TechnicalLeadReorganization.Parse(snapshot.Graph, request.ReplyJson);
        var next = reorganization.Apply(snapshot.Graph);

        var receipt = request.ArtifactObservation?.Receipt("WorkPlanRevision", snapshot.PlanSha256, next.Revision,
            () => CanonicalJson.Hash(next.Packages).Value, clock.GetUtcNow());
        await store.AppendObservedAsync(project, snapshot.PlanSha256, next, receipt, cancellation);
        await activity.AppendAsync(ActivityEvent.Create(project, RevisedKind, clock.GetUtcNow(),
            new ActivityDetails(ActivityActor.TechnicalLead, ActivityActor.HumanOwner, "ImplementationPlan", snapshot.PlanSha256,
                next.Revision, Model: request.Model, Origin: ActivityOrigin.AgentProposal)), cancellation);
        await notifier.NotifyAsync(project, CancellationToken.None);
        return next;
    }
}
