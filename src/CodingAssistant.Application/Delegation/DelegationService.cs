using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Delegation;

public sealed record ProposeDelegationRequest(int ExpectedRevision, string? PlanSha256, IReadOnlyList<string>? Operations);

/// <summary>Approval and revocation both name the exact revision and hash.</summary>
public sealed record ReviewDelegationRequest(int Revision, string? PolicySha256, string? Confirmation);

/// <summary>
/// Owner of <c>delegation_policies</c>. The planning state is read through the Planning module's own
/// query on the same transaction, so a policy is always checked against the plan in force.
/// </summary>
public interface IDelegationStore
{
    Task<DelegationState> LoadAsync(ProjectId projectId, CancellationToken cancellation);

    /// <summary>Loads the state, applies <paramref name="change"/>, and saves it with the returned activity.</summary>
    Task<T> UpdateAsync<T>(ProjectId projectId, Func<DelegationState, (T Result, IReadOnlyList<ActivityEvent> Activity)> change,
        CancellationToken cancellation);
}

/// <summary>
/// The owner's delegation policy (v1 <c>EngineeringDelegationStore</c> endpoints). These use cases never
/// start work; they record what later agent actions may be authorized against.
/// </summary>
public sealed class DelegationService(ProjectService projects, IDelegationStore store, IActivityNotifier notifier,
    TimeProvider clock)
{
    public async Task<DelegationState> ReadAsync(ProjectId projectId, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        return await store.LoadAsync(projectId, cancellation);
    }

    public Task<DelegationPolicy> ProposeAsync(ProjectId projectId, ProposeDelegationRequest request,
        CancellationToken cancellation) =>
        ChangeAsync(projectId, "DelegationProposed",
            state => state.Propose(request.ExpectedRevision, request.PlanSha256, request.Operations, clock.GetUtcNow()),
            cancellation);

    public Task<DelegationPolicy> ApproveAsync(ProjectId projectId, ReviewDelegationRequest request,
        CancellationToken cancellation) =>
        ChangeAsync(projectId, "DelegationApproved",
            state => state.Approve(request.Revision, request.PolicySha256, request.Confirmation, clock.GetUtcNow()),
            cancellation);

    public Task<DelegationPolicy> RevokeAsync(ProjectId projectId, ReviewDelegationRequest request,
        CancellationToken cancellation) =>
        ChangeAsync(projectId, "DelegationRevoked",
            state => state.Revoke(request.Revision, request.PolicySha256, request.Confirmation), cancellation);

    private async Task<DelegationPolicy> ChangeAsync(ProjectId projectId, string kind, Func<DelegationState, DelegationPolicy> change,
        CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        var policy = await store.UpdateAsync(projectId, state =>
        {
            var changed = change(state);
            var activity = ActivityEvent.Create(projectId, kind, clock.GetUtcNow(), new ActivityDetails(ActivityActor.HumanOwner,
                ReferenceType: "DelegationPolicy", ReferenceId: changed.PolicySha256, ReferenceSequence: changed.Revision));
            return (changed, (IReadOnlyList<ActivityEvent>)[activity]);
        }, cancellation);
        await notifier.NotifyAsync(projectId, CancellationToken.None);
        return policy;
    }
}
