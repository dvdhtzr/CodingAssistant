using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

public sealed partial class EfNativeEvaluationLedger
{
    private const string QualificationExecutionKind = "NativeQualificationExecutionAuthorized";
    private const string QualificationExecutionReference = "NativeQualificationExecution";

    // Host-private, one-use, exact owner authorization and possible-launch claim.
    // This is distinct from rehearsal; no caller-supplied receipt or arbitrary command.
    internal async Task<NativeQualificationDispatchClaim> CommitQualificationExecutionAsync(
        NativeOwnerLease lease, ProjectId project, NativeQualificationExecutionPlan expected, string? confirmation,
        NativeQualificationLaunchPins pins, PilotNativePreviewCoordinator.PreparedEvidence pilot, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        NativeQualificationExecutionReceipt receipt;
        NativeDispatchObligation obligation;
        await using (var context = await AdmissionContexts.CreateDbContextAsync(cancellation))
        {
            lease.RequireFor(context);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
            pins.VerifyFiles();
            var captured = await CaptureQualificationPlanAsync(context, lease, project, expected.Preflight.ProposalId,
                expected.Preflight.AdmissionId, expected.Preflight.ExpectedOutcome, pins.Preflight, pilot, cancellation);
            var current = new NativeQualificationExecutionPlan(captured.Plan, pins.BindingSha256, pilot.Request.PayloadSha256);
            expected.RequireExact(current, confirmation);
            obligation = captured.Recovery;
            if (await context.ActivityEvents.AnyAsync(e => e.ReferenceId == obligation.AttemptId &&
                (e.ReferenceType == QualificationClaimReference || e.ReferenceType == QualificationExecutionReference), cancellation))
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            var now = AdmissionClock.GetUtcNow().ToUniversalTime();
            receipt = NativeQualificationExecutionReceipt.Create(current, now);
            ActivityLog.Append(context, ActivityEvent.Create(project, QualificationExecutionKind, now,
                new ActivityDetails(ActivityActor.HumanOwner, ReferenceType: QualificationExecutionReference,
                    ReferenceId: obligation.AttemptId, SourceSha256: current.Preflight.Identity.SourceFingerprint,
                    PayloadJson: JsonSerializer.Serialize(receipt, QualificationClaimJson))));
            await PersistPossibleLaunchAsync(context, lease, obligation, pilot, cancellation);
            pins.VerifyFiles();
            lease.RequireFor(context);
            cancellation.ThrowIfCancellationRequested();
            await transaction.CommitAsync(cancellation);
        }

        await VerifyCommittedPossibleLaunchAsync(lease, obligation, cancellation);
        await VerifyQualificationExecutionAsync(lease, expected, receipt, obligation, pins, pilot, cancellation);
        return new NativeQualificationDispatchClaim(receipt, obligation);
    }

    // Reconstruct current source/coverage and prepared admission again immediately before
    // the handoff. Our own committed cleanup debt must exist; other debt still blocks.
    internal async Task VerifyQualificationExecutionAsync(NativeOwnerLease lease, NativeQualificationExecutionPlan plan,
        NativeQualificationExecutionReceipt receipt, NativeDispatchObligation obligation, NativeQualificationLaunchPins pins,
        PilotNativePreviewCoordinator.PreparedEvidence pilot, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        await VerifyCommittedPossibleLaunchAsync(lease, obligation, cancellation);
        await using var context = await AdmissionContexts.CreateDbContextAsync(cancellation);
        lease.RequireFor(context);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        pins.VerifyFiles();
        var preflight = plan.Preflight;
        var project = new ProjectId(preflight.Identity.ProjectId);
        var (proposal, review) = await FindProposalAsync(context, project, preflight.ProposalId, cancellation);
        var admission = await context.NativePilotAdmissions.SingleOrDefaultAsync(a => a.Id == preflight.AdmissionId &&
            a.AttemptId == preflight.AttemptId, cancellation) ?? throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        var current = await ReadAdmissionAsync(context, proposal, review, admission.AttemptId, pilot, cancellation);
        var rows = await context.ActivityEvents.AsNoTracking().Where(e => e.ReferenceType == QualificationExecutionReference &&
            e.ReferenceId == preflight.AttemptId).Take(2).ToListAsync(cancellation);
        var hostBinding = CanonicalJson.Hash(new
        {
            pins.Preflight.BindingSha256,
            DatabasePath = Path.GetFullPath(context.Database.GetDbConnection().DataSource),
        }).Value;
        if (rows.Count != 1 || preflight.HostBindingSha256 != hostBinding || plan.LaunchBindingSha256 != pins.BindingSha256 ||
            plan.TransportRequestSha256 != pilot.Request.PayloadSha256 || proposal.Identity != preflight.Identity ||
            !admission.Matches(proposal, admission.RequestId, current.Consent, current.Transport) ||
            obligation.IdentitySha256 != preflight.RecoveryIdentitySha256 ||
            NativeDispatchObligation.Capture(admission, proposal, current.HistoricalSummary,
                AdmissionClock.GetUtcNow()).IdentitySha256 != obligation.IdentitySha256 ||
            RuntimeProfiles.Find("static-web") is not { QualificationStatus: "QUALIFIED", ExecutableViaRegistry: false } ||
            await context.NativePilotAttempts.AnyAsync(a => a.AttemptId != obligation.AttemptId && a.CleanupPending, cancellation) ||
            await context.SourceSmokeReceipts.AnyAsync(r => !r.CleanupConfirmed, cancellation))
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        await RequireNativeCleanupEvidenceExceptAsync(context, obligation.AttemptId, cancellation);
        var row = rows[0];
        var reconstructed = NativeQualificationExecutionReceipt.Create(plan, row.CreatedUtc);
        if (receipt != reconstructed || row.ProjectId != project || row.Kind != QualificationExecutionKind ||
            row.Actor != ActivityActor.HumanOwner || row.Origin != ActivityOrigin.HostObservation ||
            row.SourceSha256 != preflight.Identity.SourceFingerprint || row.Model is not null ||
            row.ToActor is not null || row.ReferenceSequence is not null ||
            row.PayloadJson != JsonSerializer.Serialize(reconstructed, QualificationClaimJson))
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        pins.VerifyFiles();
        lease.RequireFor(context);
        cancellation.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellation);
    }
}
