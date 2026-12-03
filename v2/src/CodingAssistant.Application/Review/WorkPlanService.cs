using CodingAssistant.Application.Activity;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Review;

/// <summary>The current operational graph with the approved binding it is checked against.</summary>
public sealed record WorkPlanSnapshot(WorkPlanGraph Graph, string PlanSha256, string SourceSha256, DelegationState Delegations);

/// <summary>A Technical Lead reply with the exact delegation and binding it was produced under.</summary>
public sealed record ReorganizeWorkPlanRequest(string ReplyJson, int PolicyRevision, string PolicySha256,
    string ExpectedSourceSha256, string ExpectedPlanSha256);

/// <summary>Reads the current graph and appends one revision. Revision concurrency is enforced by the store.</summary>
public interface IWorkPlanStore
{
    Task<WorkPlanSnapshot> CurrentAsync(ProjectId project, CancellationToken cancellation);

    Task AppendAsync(ProjectId project, WorkPlanGraph graph, CancellationToken cancellation);
}

/// <summary>
/// Applies a Technical Lead reorganization only under a current ScheduleWork delegation, against the exact approved
/// plan and source. Every refusal happens before the append, so nothing is written. Takes no model dependency.
/// </summary>
public sealed class WorkPlanService(IWorkPlanStore store, IActivityWriter activity, IActivityNotifier notifier, TimeProvider clock)
{
    public const string RevisedKind = "WorkPlanRevised";

    public async Task<WorkPlanGraph> ReorganizeAsync(ProjectId project, ReorganizeWorkPlanRequest request,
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

        await store.AppendAsync(project, next, cancellation);
        await activity.AppendAsync(ActivityEvent.Create(project, RevisedKind, clock.GetUtcNow()), cancellation);
        await notifier.NotifyAsync(project, CancellationToken.None);
        return next;
    }
}
