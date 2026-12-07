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
    private readonly ProjectId _project;
    private readonly string _runId;
    private readonly string _behavioralReviewId;

    private NativeEvaluationPlanningSession(NativeOwnerLease lease, EfNativeEvaluationLedger ledger,
        NativeEvaluationIdentity identity)
    {
        _lease = lease;
        _ledger = ledger;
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
            return new(lease, ledger, identity);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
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
