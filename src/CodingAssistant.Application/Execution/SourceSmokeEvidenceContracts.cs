using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

/// <summary>Pure source scope inspection, implemented by CodeAtlas; Infrastructure uses it on one transactional snapshot.</summary>
public interface ISourceSmokeScopeInspector
{
    SourceSmokeScopeBinding? Inspect(VerificationSource source);

    /// <summary>The scope for web tests in Docker. It also accepts a project that is static web only by its approved style.</summary>
    SourceSmokeScopeBinding? InspectForWebTests(VerificationSource source);
}

public sealed record SourceSmokeReceiptView(string Id, string TaskId, string RunId, string RequestId,
    string PlanSha256, string SourceSha256, string ScopeSha256, string LineageSha256, string ReviewBindingSha256,
    SourceSmokePins Pins, string State, SourceSmokeResult? Report, DateTimeOffset StartedUtc, DateTimeOffset? FinishedUtc,
    bool Current, bool CleanupConfirmed, bool Verified)
{
    public static SourceSmokeReceiptView From(SourceSmokeReceipt item, SourceSmokeScopeBinding? current) =>
        new(item.Id, item.ProjectId.Value, item.RunId, item.RequestId, item.PlanSha256, item.SourceSha256,
            item.ScopeSha256, item.LineageSha256, item.ReviewBindingSha256, item.Pins, item.State.ToString(), item.Report(),
            item.StartedUtc, item.FinishedUtc, item.IsCurrent(current), item.CleanupConfirmed, false);
}

public sealed record SourceSmokeReservation(SourceSmokeReceiptView Receipt, bool Created);

/// <summary>Internal control-plane persistence, not a runtime adapter. A reservation is not permission to dispatch.</summary>
public interface ISourceSmokeEvidenceStore
{
    Task<SourceSmokeReservation> ReserveAsync(ProjectId projectId, string runId, SourceSmokeAdmission admission, CancellationToken cancellation);

    Task<SourceSmokeReceiptView> RecordAsync(ProjectId projectId, string receiptId, SourceSmokeObservation observation,
        CancellationToken cancellation);

    Task<IReadOnlyList<SourceSmokeReceiptView>> ListAsync(ProjectId projectId, string runId, CancellationToken cancellation);

    Task RecoverAsync(CancellationToken cancellation);
}
