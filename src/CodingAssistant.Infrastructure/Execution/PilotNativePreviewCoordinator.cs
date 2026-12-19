using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>
/// Owner-host-only preview orchestration. External read-only inspection/preview occurs outside the
/// SQLite transaction; the ledger recaptures the complete transport snapshot inside its write.
/// Not registered in production; actual V8 review and owner-local configuration remain required.
/// </summary>
internal static class PilotNativePreviewCoordinator
{
    internal static async Task<NativePilotAdmission> PrepareAsync(EfNativeEvaluationLedger ledger, ProjectId projectId,
        string proposalId, string requestId, string attemptId, PilotInspectorBinding pins, string trustedReceiptName,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        _ = HexId.Require(requestId);
        _ = HexId.Require(attemptId);
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        using var lease = await ledger.AcquireNativeOwnerLeaseAsync(cancellation);
        var reader = await CapturePreparedEvidenceAsync(ledger, lease, projectId, proposalId, attemptId, pins,
            trustedReceiptName, cancellation);
        return await ledger.PrepareAdmissionAsync(projectId, proposalId, requestId, attemptId, reader, cancellation);
    }

    // A future qualified owner must retain the same lease through fresh evidence capture,
    // claim commit, launch and cleanup. This method only reconstructs read-only evidence.
    internal static async Task<PreparedEvidence> CapturePreparedEvidenceAsync(EfNativeEvaluationLedger ledger,
        NativeOwnerLease lease, ProjectId projectId, string proposalId, string attemptId, PilotInspectorBinding pins,
        string trustedReceiptName, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        _ = HexId.Require(attemptId);
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        await ledger.RequireNativeOwnerLeaseAsync(lease, cancellation);
        // Refuse environment overrides before either external read-only operation.
        var inherited = new System.Diagnostics.ProcessStartInfo(pins.NodeExecutable).Environment;
        _ = PilotPreviewEnvironment.Build(inherited, pins.NodeSha256, pins.DockerExecutable, pins.DockerSha256);
        var capture = await ledger.CaptureTransportAsync(projectId, proposalId, cancellation);
        var history = await PilotHistoricalInspector.InspectAsync(pins, cancellation);
        var request = PilotTransportRequest.Prepare(pins, history, capture, trustedReceiptName, attemptId);
        var raw = await NativePreviewJob.PreviewAsync(request, cancellation);
        var observed = await PilotHistoricalInspector.InspectAsync(pins, cancellation);
        var current = await ledger.CaptureTransportAsync(projectId, proposalId, cancellation);
        var preview = request.Complete(raw, current, observed);
        cancellation.ThrowIfCancellationRequested();

        await ledger.RequireNativeOwnerLeaseAsync(lease, cancellation);
        return new PreparedEvidence(lease, request, current, observed, preview);
    }

    // No subprocess, network or nested database context is invoked by the evidence reader.
    // This reader is exact to one prepared proposal/attempt; the ledger does not accept a stale snapshot.
    internal sealed class PreparedEvidence(NativeOwnerLease lease, PilotTransportRequest request, NativeTransportSnapshot snapshot,
        PilotHistoricalInspection history, PilotTransportPreview preview) : INativePilotEvidenceReader
    {
        internal PilotTransportRequest Request => request;
        internal NativeTransportSnapshot Snapshot => snapshot;
        internal PilotHistoricalInspection History => history;
        internal PilotTransportPreview Preview => preview;

        public Task<NativePilotEvidence?> ReadAsync(AppDbContext context, string proposalId, string attemptId,
            CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            lease.RequireFor(context);
            if (context.Database.CurrentTransaction is null || proposalId != snapshot.ProposalId ||
                attemptId != request.Selection.AttemptId)
            {
                throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
            }

            request.VerifyFiles();
            return Task.FromResult<NativePilotEvidence?>(new NativePilotEvidence(history.BindingSha256,
                history.Summary, preview.DescriptorJson, snapshot));
        }
    }
}
