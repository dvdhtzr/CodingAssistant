using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Coordination;

public sealed record CoordinationSourceConfirmation(CoordinationGrantBinding Binding, string AdmissionSha256, string Confirmation);

public sealed record CoordinationSourceDecision(string GrantId, int Revision, string GrantSha256, int PlanRevision,
    string PlanSha256, string Confirmation);

public sealed record CoordinationSourceAdmission(string RunId, JobId JobId, bool Created);

public sealed record CoordinationSourceWakeIdentity(ProjectId ProjectId, string GrantId, int Revision, string GrantSha256,
    CoordinationGrantState State, DateTimeOffset ExpiresUtc);

public interface ICoordinationSourceAdmissionStore
{
    Task<CoordinationSourceConfirmation> PreviewSourceAsync(ProjectId project, string grantId, int revision,
        string grantSha256, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation);

    Task<CoordinationSourceAdmission> ConfirmSourceAsync(ProjectId project, CoordinationSourceDecision decision,
        IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation);
}

public interface ICoordinationSourceLifecycleStore
{
    Task<CoordinationPlanningGrantView> PreviewSourceGrantAsync(ProjectId project, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset expiresUtc, CancellationToken cancellation);

    Task<CoordinationPlanningGrantView> ApproveSourceGrantAsync(ProjectId project, CoordinationGrantDecision decision,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation);

    Task<CoordinationPlanningGrantView?> ReadSourceGrantAsync(ProjectId project, CancellationToken cancellation);

    Task<IReadOnlyList<JobId>> RevokeSourceGrantAsync(ProjectId project, CoordinationGrantDecision decision,
        CancellationToken cancellation);

    Task<CoordinationSourceWakeIdentity?> IdentifyWakeAsync(JobContext completed, CancellationToken cancellation);

    Task<CoordinationWakeResult> AdvanceSourceAsync(CoordinationSourceWakeIdentity identity,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation);

    Task<IReadOnlyList<JobId>> InterruptSourceAsync(ProjectId project, string grantId, int revision, string grantSha256,
        CoordinationStopReason reason, CancellationToken cancellation);

    Task<CoordinationExpiryResult> ExpireDueAsync(CancellationToken cancellation);

    Task<CoordinationReconciliation> ReconcileAsync(ProjectId project, CoordinationPhase phase, string grantId,
        CancellationToken cancellation);
}

public interface ICoordinationSourceWake
{
    Task AfterSucceededAsync(JobContext job);
}

public sealed record CoordinationExpiryResult(IReadOnlyList<ProjectId> Projects, IReadOnlyList<JobId> Jobs);

public sealed record CoordinationReconciliationEntry(CoordinationOperationView Intent, string? JobState,
    int? Attempt, string? JobBindingSha256, bool DurableSuccessPair, bool ReceiptPresent);

/// <summary>Readback only. Presence of a receipt is not runtime qualification or restored authority.</summary>
public sealed record CoordinationReconciliation(CoordinationPlanningGrantView Grant,
    IReadOnlyList<CoordinationReconciliationEntry> Entries)
{
    public bool MayReplay => false;
    public bool SourceWriteAuthorized => false;
    public bool ExecutionEnabled => false;
}


/// <summary>Fence the attached exact grant before signalling cancellation of an unfinished job.</summary>
public interface ICoordinationJobCancellationFence
{
    Task FenceCancellationAsync(JobId id, CancellationToken cancellation);
}
