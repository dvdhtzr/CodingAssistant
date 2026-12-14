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

    Task<IReadOnlyList<JobId>> ExpireDueAsync(CancellationToken cancellation);
}

public interface ICoordinationSourceWake
{
    Task AfterSucceededAsync(JobContext job);
}
