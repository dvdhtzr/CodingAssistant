using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

internal sealed partial class NativeEvaluationPlanningSession
{
    // Qualification-only recovery for exactly one provably unlaunched predecessor.
    // Fresh pinned host inspection outside the SQLite transaction; retain this lease.
    internal async Task<NativeQualificationSuccessorPlan> PreviewSuccessorAsync(string inspectorSha256,
        string bridgeSha256, IReadOnlyList<string> receiptNames, CancellationToken cancellation)
    {
        await _ledger.RequireNativeOwnerLeaseAsync(_lease, cancellation);
        NativeCleanupObservationCoordinator.RequirePrivateJournalRoot();
        var pins = _request.PreparePilotInspector(inspectorSha256, bridgeSha256, receiptNames);
        var history = await PilotHistoricalInspector.InspectAsync(pins, cancellation);
        var plan = await _ledger.PreviewSuccessorAsync(_lease, Identity, history, cancellation);
        RequirePrelaunchAbsence(plan);
        pins.VerifyFiles();
        return plan;
    }

    internal async Task<NativeEvaluationReview> StageSuccessorAsync(NativeQualificationSuccessorPlan expected, string? confirmation,
        string inspectorSha256, string bridgeSha256, IReadOnlyList<string> receiptNames, CancellationToken cancellation)
    {
        var current = await PreviewSuccessorAsync(inspectorSha256, bridgeSha256, receiptNames, cancellation);
        if (current != expected || confirmation != current.Confirmation)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var pins = _request.PreparePilotInspector(inspectorSha256, bridgeSha256, receiptNames);
        var history = await PilotHistoricalInspector.InspectAsync(pins, cancellation);
        RequirePrelaunchAbsence(current);
        pins.VerifyFiles();
        return await _ledger.StageSuccessorAsync(_lease, Identity, history, expected, confirmation, cancellation);
    }

    internal async Task<NativeMissingJournalPlan> PreviewMissingJournalAsync(NativeQualificationExecutionPlan failed,
        string inspectorSha256, string bridgeSha256, IReadOnlyList<string> receipts,
        IReadOnlyDictionary<string, string> cleanupPins, string observerHash, CancellationToken cancellation)
    {
        var historicalPins = _request.PreparePilotInspector(inspectorSha256, bridgeSha256, receipts);
        var history = await PilotHistoricalInspector.InspectAsync(historicalPins, cancellation);
        var pins = new NativeMissingJournalPins(_request.PrepareQualificationCleanupPins(cleanupPins).Observer,
            _request.RepositoryRoot, observerHash);
        var result = await _ledger.PreviewMissingJournalAsync(_lease, Identity, failed, history, pins, cancellation);
        historicalPins.VerifyFiles();
        pins.VerifyFiles();
        return result;
    }

    internal async Task<NativeEvaluationReview> CommitMissingJournalAndReviewAsync(NativeQualificationExecutionPlan failed,
        NativeMissingJournalPlan expected, string? confirmation, string inspectorSha256, string bridgeSha256,
        IReadOnlyList<string> receipts, IReadOnlyDictionary<string, string> cleanupPins, string observerHash,
        CancellationToken cancellation)
    {
        var historicalPins = _request.PreparePilotInspector(inspectorSha256, bridgeSha256, receipts);
        var history = await PilotHistoricalInspector.InspectAsync(historicalPins, cancellation);
        var pins = new NativeMissingJournalPins(_request.PrepareQualificationCleanupPins(cleanupPins).Observer,
            _request.RepositoryRoot, observerHash);
        historicalPins.VerifyFiles();
        return await _ledger.CommitMissingJournalAndReviewAsync(_lease, Identity, failed, history, pins, expected,
            confirmation, cancellation);
    }

    private static void RequirePrelaunchAbsence(NativeQualificationSuccessorPlan plan)
    {
        NativeCleanupObservationCoordinator.RequirePrivateJournalRoot();
        var attempt = HexId.Require(plan.Binding.PredecessorAttemptId);
        var journal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant", "pilot-attempts");
        // Enumerate (not File.Exists, which can hide access errors). Never delete or
        // infer cleanup from an archived journal. Any predecessor journal blocks.
        if (Directory.EnumerateFileSystemEntries(journal).Any(path =>
            string.Equals(Path.GetFileName(path), "active", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileName(path), "attempt-" + attempt, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DomainException(ErrorCode.PilotNativeCleanupPending);
        }

        NativePreviewJob.RequirePrelaunchJobsAbsent(attempt);
    }
}
