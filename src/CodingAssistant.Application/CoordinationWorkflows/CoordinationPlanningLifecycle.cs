using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.CoordinationWorkflows;

public sealed record CoordinationGrantDecision(string GrantId, int Revision, string BindingSha256, string Confirmation);

public sealed record CoordinationPlanningGrantView(CoordinationGrantBinding Binding, string BindingSha256,
    CoordinationGrantState State, CoordinationStopReason? StopReason, IReadOnlyList<CoordinationOperationView> Operations);

public sealed record CoordinationOperationView(string Id, string JobId, CoordinationOperation Operation,
    CoordinationIntentState State, string? ResultSha256, CoordinationStopReason? StopReason);

/// <summary>Only Host-derived baseline and model observations may be supplied to this store.
/// Approval is separate from preview, and no method starts a model or replays a job.</summary>
public interface ICoordinationPlanningLifecycleStore
{
    Task<CoordinationPlanningGrantView> PreviewAsync(ProjectId project, IReadOnlyList<CoordinationModel> models,
        DateTimeOffset expiresUtc, CancellationToken cancellation);

    Task<CoordinationPlanningGrantView> ApproveAsync(ProjectId project, CoordinationGrantDecision decision,
        IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation);

    Task<CoordinationPlanningGrantView?> ReadAsync(ProjectId project, CancellationToken cancellation);

    Task<IReadOnlyList<JobId>> RevokeAsync(ProjectId project, CoordinationGrantDecision decision,
        CancellationToken cancellation);

    Task<CoordinationWakeResult> AdvanceAsync(ProjectId project, CancellationToken cancellation);

    Task<IReadOnlyList<JobId>> InterruptAsync(ProjectId project, string grantId, int revision,
        string bindingSha256, CoordinationStopReason reason, CancellationToken cancellation);

    Task RecoverAsync(CancellationToken cancellation);
}

public sealed record CoordinationWakeResult(string Disposition, JobId? JobId = null, bool Created = false);
