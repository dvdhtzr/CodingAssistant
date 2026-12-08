using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Explicit owner-local planning session, not registered as an HTTP service or execution adapter.
/// A fresh pinned binder invocation is required to open a session; the preview is never imported from HTTP,
/// persisted as an attestation, or reused across host restarts. Every ledger transition recaptures current evidence.</summary>
internal sealed class NativeEvaluationPlanningSession : IDisposable
{
    private readonly NativeOwnerLease _lease;
    private readonly EfNativeEvaluationLedger _ledger;
    private readonly NativeEvaluationBinderRequest _request;
    private readonly ProjectId _project;
    private readonly string _runId;
    private readonly string _behavioralReviewId;

    private NativeEvaluationPlanningSession(NativeOwnerLease lease, EfNativeEvaluationLedger ledger,
        NativeEvaluationIdentity identity, NativeEvaluationBinderRequest request)
    {
        _lease = lease;
        _ledger = ledger;
        _request = request;
        Identity = identity;
        _project = new ProjectId(identity.ProjectId);
        _runId = identity.RunId;
        _behavioralReviewId = identity.BehavioralReviewId;
    }

    internal NativeEvaluationIdentity Identity { get; }

    internal static async Task<NativeEvaluationPlanningSession> OpenAsync(IDbContextFactory<AppDbContext> contexts,
        IBehavioralContractInspector behavioral, ModelDefaults defaults, INativeEvaluationPlanning planning,
        INativeEvaluationInspector inspector, TimeProvider clock, ProjectId project, string runId, string reviewId,
        NativeEvaluationBinderPins pins, IBehavioralAssertionProjector projector, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        _ = HexId.Require(runId);
        _ = HexId.Require(reviewId);
        cancellation.ThrowIfCancellationRequested();
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        var lease = NativeOwnerLease.AcquireFor(db);
        try
        {
            var historical = await EfBehavioralReviewStore.RequireAdvisoryMappingAsync(db, project, runId,
                JobId.Parse(reviewId), cancellation);
            var inspection = NativeEvaluationBinderRequest.PrepareInspection(pins);
            var driverEvidence = await NativeDriverQualification.InspectUnderLeaseAsync(db, lease, inspection, pins,
                historical.Binding.Driver.EvaluatorSha256, cancellation);
            var driver = BehavioralDriverEvidenceSource.Bind(driverEvidence, pins);
            db.ChangeTracker.Clear();
            NativeEvaluationPlanningInput captured;
            await using (var transaction = await db.Database.BeginTransactionAsync(cancellation))
            {
                var source = await EfEngineeringVerificationReader.ReadAsync(db, project, runId, cancellation);
                var contract = await EfBehavioralReviewStore.RequireCoverageContractAsync(db, behavioral, projector, defaults,
                    project, runId, JobId.Parse(reviewId), driver, cancellation);
                captured = planning.Capture(source, contract, pins.ReceiptName);
                await transaction.CommitAsync(cancellation);
            }

            // Release the SQLite transaction before the fixed host metadata subprocess.
            var request = NativeEvaluationBinderRequest.Prepare(pins, captured);
            var raw = await NativePreviewJob.EvaluatePlanAsync(request, cancellation);
            using var json = JsonDocument.Parse(raw);
            // The two independently pinned metadata calls must identify the exact same fixture.
            var qualification = json.RootElement.GetProperty("qualification");
            var inspectionWire = JsonSerializer.Serialize(new
            {
                status = "TRUSTED_FIXTURE_BINDING_INSPECTED",
                qualification,
                executionEnabled = false,
                runtimeQualified = false,
                generatedArtifactVerified = false,
            });
            var binderDriver = NativeDriverQualification.Parse(inspectionWire, pins.ReceiptName, pins.ReceiptSha256,
                driverEvidence.EvaluatorSha256, driverEvidence.DriverSha256);
            if (binderDriver != driverEvidence)
            {
                throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
            }

            var reader = new SessionEvidence(lease, request, behavioral, defaults, planning, pins.ReceiptName,
                project, runId, reviewId, json.RootElement.Clone(), projector, driver, inspection);
            NativeEvaluationIdentity identity;
            await using (var fresh = await contexts.CreateDbContextAsync(cancellation))
            await using (var transaction = await fresh.Database.BeginTransactionAsync(cancellation))
            {
                var source = await EfEngineeringVerificationReader.ReadAsync(fresh, project, runId, cancellation);
                var evidence = await reader.ReadAsync(fresh, project, runId, reviewId, cancellation)
                    ?? throw new DomainException(ErrorCode.BehavioralContractReviewRequired);
                identity = inspector.Inspect(source, evidence);
                identity.RequireValid();
                await transaction.CommitAsync(cancellation);
            }

            var ledger = new EfNativeEvaluationLedger(contexts, reader, inspector, clock);
            return new(lease, ledger, identity, request);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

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

    internal Task<NativeEvaluationReview> StageAsync(string expectedReviewSha256, string requestId, CancellationToken cancellation) =>
        _ledger.StageReviewAsync(_project, _runId, _behavioralReviewId, expectedReviewSha256, requestId, cancellation);

    internal Task<NativeEvaluationReview> AcknowledgeAsync(string reviewId, string confirmation, CancellationToken cancellation) =>
        _ledger.AcknowledgeAsync(_project, reviewId, confirmation, cancellation);

    internal Task<NativeExecutionProposal> ProposeAsync(string reviewId, string requestId, CancellationToken cancellation) =>
        _ledger.ProposeAsync(_project, reviewId, requestId, cancellation);

    internal Task<NativeTransportSnapshot> CaptureTransportAsync(string proposalId, CancellationToken cancellation) =>
        _ledger.CaptureTransportAsync(_project, proposalId, cancellation);

    internal Task AuthorizeClosedAsync(string proposalId, string confirmation, CancellationToken cancellation) =>
        _ledger.AuthorizeClosedAsync(_project, proposalId, confirmation, cancellation);

    // Preparation is read-only with respect to Docker and the generated artifact. The only
    // durable writes are the existing prepared admission and single-use attempt reservation.
    // Keep the planning session's exclusive owner lease; never reacquire it recursively.
    internal async Task<NativePilotAdmission> PrepareAdmissionAsync(string proposalId, string requestId, string attemptId,
        string inspectorSha256, string bridgeSha256, IReadOnlyList<string> receiptNames, CancellationToken cancellation)
    {
        _ = HexId.Require(requestId);
        var reader = await CaptureAdmissionEvidenceAsync(proposalId, attemptId, inspectorSha256, bridgeSha256,
            receiptNames, cancellation);
        return await _ledger.PrepareAdmissionAsync(_project, proposalId, requestId, attemptId, reader, cancellation);
    }

    internal async Task AuthorizeAdmissionClosedAsync(string proposalId, string admissionId, string attemptId,
        string? confirmation, string inspectorSha256, string bridgeSha256, IReadOnlyList<string> receiptNames,
        CancellationToken cancellation)
    {
        _ = HexId.Require(admissionId);
        var reader = await CaptureAdmissionEvidenceAsync(proposalId, attemptId, inspectorSha256, bridgeSha256,
            receiptNames, cancellation);
        await _ledger.AuthorizeAdmissionClosedAsync(_project, admissionId, confirmation, reader, cancellation);
    }

    internal async Task<NativeQualificationPlan> PrepareQualificationPlanAsync(string proposalId, string admissionId,
        string attemptId, NativeQualificationExpectedOutcome expectedOutcome, string inspectorSha256, string bridgeSha256,
        IReadOnlyList<string> receiptNames, IReadOnlyDictionary<string, string> cleanupPins, CancellationToken cancellation)
    {
        _ = HexId.Require(admissionId);
        await _ledger.RequireNativeOwnerLeaseAsync(_lease, cancellation);
        var pilot = _request.PreparePilotInspector(inspectorSha256, bridgeSha256, receiptNames);
        var pins = new NativeQualificationPins(_request, pilot, _request.PrepareQualificationCleanupPins(cleanupPins));
        var reader = await PilotNativePreviewCoordinator.CapturePreparedEvidenceAsync(_ledger, _lease, _project,
            proposalId, attemptId, pilot, _request.ReceiptName, cancellation);
        return await _ledger.ReadQualificationPlanAsync(_lease, _project, proposalId, admissionId, expectedOutcome,
            pins, reader, cancellation);
    }

    internal async Task ValidateQualificationConfirmationClosedAsync(NativeQualificationPlan expected, string? confirmation,
        string inspectorSha256, string bridgeSha256, IReadOnlyList<string> receiptNames,
        IReadOnlyDictionary<string, string> cleanupPins, CancellationToken cancellation)
    {
        var current = await PrepareQualificationPlanAsync(expected.ProposalId, expected.AdmissionId, expected.AttemptId,
            expected.ExpectedOutcome, inspectorSha256, bridgeSha256, receiptNames, cleanupPins, cancellation);
        expected.RequireExact(current, confirmation);
        // Exact confirmation is necessary but not sufficient. The separately pinned executable
        // qualification adapter and durable grant/claim consumption have not been qualified.
        throw new DomainException(ErrorCode.EvaluationExecutionAdapterNotQualified);
    }

    // Only the disposable qualification test calls this rehearsal seam. It consumes an
    // attempt and deliberately leaves cleanup debt in that disposable database; no launch.
    internal async Task<NativeQualificationClaimReceipt> RehearseQualificationClaimAsync(NativeQualificationClaimPreview preview,
        string? confirmation, string inspectorSha256, string bridgeSha256, IReadOnlyList<string> receiptNames,
        IReadOnlyDictionary<string, string> cleanupPins, CancellationToken cancellation)
    {
        await _ledger.RequireNativeOwnerLeaseAsync(_lease, cancellation);
        var pilot = _request.PreparePilotInspector(inspectorSha256, bridgeSha256, receiptNames);
        var pins = new NativeQualificationPins(_request, pilot, _request.PrepareQualificationCleanupPins(cleanupPins));
        var reader = await PilotNativePreviewCoordinator.CapturePreparedEvidenceAsync(_ledger, _lease, _project,
            preview.Plan.ProposalId, preview.Plan.AttemptId, pilot, _request.ReceiptName, cancellation);
        return await _ledger.RehearseQualificationClaimAsync(_lease, _project, preview, confirmation, pins, reader, cancellation);
    }

    internal async Task VerifyQualificationClaimReceiptAsync(NativeQualificationClaimPreview preview,
        NativeQualificationClaimReceipt receipt, string inspectorSha256, string bridgeSha256,
        IReadOnlyList<string> receiptNames, IReadOnlyDictionary<string, string> cleanupPins, CancellationToken cancellation)
    {
        await _ledger.RequireNativeOwnerLeaseAsync(_lease, cancellation);
        var pilot = _request.PreparePilotInspector(inspectorSha256, bridgeSha256, receiptNames);
        var pins = new NativeQualificationPins(_request, pilot, _request.PrepareQualificationCleanupPins(cleanupPins));
        await _ledger.VerifyQualificationClaimReceiptAsync(_lease, preview, receipt, pins, cancellation);
    }

    // Owner-local only. Not registered as a product service, endpoint or tool.
    private async Task<(NativeQualificationLaunchPins Pins, PilotNativePreviewCoordinator.PreparedEvidence Pilot)>
        CaptureQualificationLaunchAsync(string proposalId, string attemptId, string inspectorSha256, string bridgeSha256,
            IReadOnlyList<string> receiptNames, IReadOnlyDictionary<string, string> cleanupPins, string launchBridgeSha256,
            CancellationToken cancellation)
    {
        await _ledger.RequireNativeOwnerLeaseAsync(_lease, cancellation);
        var pilot = _request.PreparePilotInspector(inspectorSha256, bridgeSha256, receiptNames);
        var pins = new NativeQualificationLaunchPins(
            new NativeQualificationPins(_request, pilot, _request.PrepareQualificationCleanupPins(cleanupPins)), launchBridgeSha256);
        var reader = await PilotNativePreviewCoordinator.CapturePreparedEvidenceAsync(_ledger, _lease, _project,
            proposalId, attemptId, pilot, _request.ReceiptName, cancellation);
        pins.VerifyFiles();
        return (pins, reader);
    }

    internal async Task<NativeQualificationExecutionPlan> PrepareExecutionQualificationPlanAsync(string proposalId,
        string admissionId, string attemptId, NativeQualificationExpectedOutcome expectedOutcome, string inspectorSha256,
        string bridgeSha256, IReadOnlyList<string> receiptNames, IReadOnlyDictionary<string, string> cleanupPins,
        string launchBridgeSha256, CancellationToken cancellation)
    {
        var (pins, pilot) = await CaptureQualificationLaunchAsync(proposalId, attemptId, inspectorSha256, bridgeSha256,
            receiptNames, cleanupPins, launchBridgeSha256, cancellation);
        var preflight = await _ledger.ReadQualificationPlanAsync(_lease, _project, proposalId, admissionId,
            expectedOutcome, pins.Preflight, pilot, cancellation);
        await NativePreviewJob.ProbeQualificationTransportAsync(_ledger, _lease, pins, pilot, cancellation);
        return new NativeQualificationExecutionPlan(preflight, pins.BindingSha256, pilot.Request.PayloadSha256);
    }

    internal async Task ProbeQualificationOwnerAsync(string inspectorSha256, string bridgeSha256,
        IReadOnlyList<string> receiptNames, IReadOnlyDictionary<string, string> cleanupPins, string launchBridgeSha256,
        CancellationToken cancellation)
    {
        await _ledger.RequireNativeOwnerLeaseAsync(_lease, cancellation);
        var pilot = _request.PreparePilotInspector(inspectorSha256, bridgeSha256, receiptNames);
        var pins = new NativeQualificationLaunchPins(
            new NativeQualificationPins(_request, pilot, _request.PrepareQualificationCleanupPins(cleanupPins)), launchBridgeSha256);
        await NativePreviewJob.ProbeQualificationOwnerAsync(pins, cancellation);
        await NativePreviewJob.ProbeQualificationForeignClientRefusedAsync(pins, cancellation);
    }

    // The exact executable consent must come from the human owner. Tests never call
    // this path with matching consent; no fixture or environment switch grants launch.
    internal async Task<NativeQualificationExecutionResult> ExecuteQualificationAsync(NativeQualificationExecutionPlan expected,
        string? confirmation, string inspectorSha256, string bridgeSha256, IReadOnlyList<string> receiptNames,
        IReadOnlyDictionary<string, string> cleanupPins, string launchBridgeSha256, CancellationToken cancellation)
    {
        var preflight = expected.Preflight;
        var (pins, pilot) = await CaptureQualificationLaunchAsync(preflight.ProposalId, preflight.AttemptId,
            inspectorSha256, bridgeSha256, receiptNames, cleanupPins, launchBridgeSha256, cancellation);
        NativeCleanupObservationCoordinator.RequirePrivateJournalRoot();
        var claim = await _ledger.CommitQualificationExecutionAsync(_lease, _project, expected, confirmation,
            pins, pilot, cancellation);
        NativeQualificationObservation observation;
        try
        {
            observation = await NativePreviewJob.DispatchQualificationAsync(_ledger, _lease, expected, claim,
                pins, pilot, cancellation);
        }
        finally
        {
            // A failed/cancelled dispatch is terminal, never replayed. Do not erase
            // cleanup debt. Startup recovery handles interruption during claim commit.
            await _ledger.RevokeProposalAsync(_project, preflight.ProposalId, CancellationToken.None);
        }

        var request = await _ledger.CaptureCleanupRequestAsync(_lease, preflight.AttemptId, cancellation);
        var observerPins = pins.Preflight.Cleanup.Observer;
        var independent = await NativeCleanupObservationCoordinator.ObserveAsync(_ledger, _lease, preflight.AttemptId,
            observerPins, cancellation);
        // Disagreement must leave the durable cleanup fence intact. Do not persist a
        // terminal receipt before comparing the independently observed journal.
        if (independent.JournalSha256 != observation.JournalSha256)
        {
            throw new DomainException(ErrorCode.PilotNativeCleanupResponseInvalid);
        }

        var receipt = await _ledger.CommitCleanupConfirmationAsync(_lease, request, independent, observerPins, cancellation);
        return new NativeQualificationExecutionResult(claim.Receipt, observation, receipt.ReceiptSha256);
    }

    internal async Task RevokeProposalAsync(string proposalId, CancellationToken cancellation)
    {
        await _ledger.RequireNativeOwnerLeaseAsync(_lease, cancellation);
        await _ledger.RevokeProposalAsync(_project, proposalId, cancellation);
    }

    private async Task<INativePilotEvidenceReader> CaptureAdmissionEvidenceAsync(string proposalId, string attemptId,
        string inspectorSha256, string bridgeSha256, IReadOnlyList<string> receiptNames, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        _ = HexId.Require(proposalId);
        _ = HexId.Require(attemptId);
        await _ledger.RequireNativeOwnerLeaseAsync(_lease, cancellation);
        var pins = _request.PreparePilotInspector(inspectorSha256, bridgeSha256, receiptNames);
        var reader = await PilotNativePreviewCoordinator.CapturePreparedEvidenceAsync(_ledger, _lease, _project,
            proposalId, attemptId, pins, _request.ReceiptName, cancellation);
        _request.VerifyFiles();
        return reader;
    }

    public void Dispose() => _lease.Dispose();

    private sealed class SessionEvidence(NativeOwnerLease lease, NativeEvaluationBinderRequest request,
        IBehavioralContractInspector behavioral, ModelDefaults defaults, INativeEvaluationPlanning planning,
        string receiptName, ProjectId project, string runId, string reviewId, JsonElement preview,
        IBehavioralAssertionProjector projector, BehavioralDriverBinding driver, NativeEvaluationBinderRequest inspection) : INativeEvaluationEvidenceReader
    {
        public async Task<NativeEvaluationEvidence?> ReadAsync(AppDbContext context, ProjectId projectId,
            string requestedRunId, string behavioralReviewId, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            lease.RequireFor(context);
            if (context.Database.CurrentTransaction is null || projectId != project || requestedRunId != runId ||
                behavioralReviewId != reviewId)
            {
                throw new DomainException(ErrorCode.SourceScopeChanged);
            }

            request.VerifyFiles();
            inspection.VerifyFiles();
            var contract = await EfBehavioralReviewStore.RequireCoverageContractAsync(context, behavioral, projector, defaults,
                project, runId, JobId.Parse(reviewId), driver, cancellation);
            var source = await EfEngineeringVerificationReader.ReadAsync(context, project, runId, cancellation);
            var current = planning.Capture(source, contract, receiptName);
            if (current != request.Input)
            {
                throw new DomainException(ErrorCode.SourceScopeChanged);
            }

            inspection.VerifyFiles();
            request.VerifyFiles();
            return new(contract.ReviewId, contract.ProjectId, "Reviewed", contract.EvaluatorSha256,
                contract.ContractSha256, contract.Contract, preview, contract.CoverageAuthoritySha256);
        }
    }
}
