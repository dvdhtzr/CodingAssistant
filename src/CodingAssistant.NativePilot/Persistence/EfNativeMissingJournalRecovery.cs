using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

public sealed partial class EfNativeEvaluationLedger
{
    private sealed record PostRecoveryReviewReceipt(string Version, string AttemptId, string DispositionSha256,
        string PlanSha256, string ReviewId, string Generation, string ConfirmationSha256);

    // The only missing-journal recovery lane. The original failed plan is a comparison
    // target, not authority. Bind to the durable original and successor receipts.
    private async Task<(NativeMissingJournalBinding Binding, NativeDispatchObligation Obligation)> CaptureMissingJournalBindingAsync(
        AppDbContext db, NativeOwnerLease lease, NativeEvaluationIdentity identity, NativeQualificationExecutionPlan failed,
        PilotHistoricalInspection history, CancellationToken cancellation)
    {
        lease.RequireFor(db);
        var old = failed.Preflight;
        var project = ProjectId.Parse(identity.ProjectId);
        var current = await ReadCurrentAsync(db, project, identity.RunId, identity.BehavioralReviewId, cancellation);
        if (current != identity || old.Identity != current || old.ExpectedOutcome != NativeQualificationExpectedOutcome.ChecksPassedNotVerified ||
            !Sha256Hex.IsValid(current.CoverageAuthoritySha256) ||
            await db.NativePilotAttempts.CountAsync(a => a.CleanupPending, cancellation) != 1 ||
            await db.NativeDispatchObligations.CountAsync(cancellation) != 1 ||
            await db.NativeCleanupReceipts.AnyAsync(cancellation) ||
            await db.NativeMissingJournalDispositions.AnyAsync(cancellation) ||
            await db.NativeExecutionProposals.AnyAsync(p => p.State == NativeEvaluationProposalState.Proposed, cancellation) ||
            await db.NativePilotAdmissions.AnyAsync(a => a.State == NativePilotAdmissionState.Prepared, cancellation) ||
            await db.SourceSmokeReceipts.AnyAsync(r => !r.CleanupConfirmed, cancellation))
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        var obligation = await RequireTerminalCleanupIdentityAsync(db, old.AttemptId, cancellation);
        var (proposal, review) = await FindProposalAsync(db, project, obligation.ProposalId, cancellation);
        var admission = await db.NativePilotAdmissions.SingleAsync(a => a.Id == obligation.AdmissionId, cancellation);
        var original = await db.NativeEvaluationReviews.SingleAsync(r => r.IdentitySha256 == CanonicalJson.Hash(identity).Value, cancellation);
        var predecessor = await ReadPredecessorAsync(db, identity, original.Id, cancellation);
        if (!review.IsSuccessor() || review.RequestId != predecessor.Generation || review.Identity != identity ||
            review.State != NativeEvaluationReviewState.Reviewed || proposal.State != NativeEvaluationProposalState.Revoked ||
            admission.State != NativePilotAdmissionState.Revoked || !proposal.Matches(review, identity, proposal.RequestId) ||
            old.RecoveryIdentitySha256 != obligation.IdentitySha256 || old.ProposalId != obligation.ProposalId ||
            old.AdmissionId != obligation.AdmissionId || old.AuthorizationSha256 != obligation.AuthorizationSha256 ||
            old.ConsentSha256 != obligation.ConsentSha256 || old.DescriptorSha256 != obligation.DescriptorSha256 ||
            old.TransportSha256 != obligation.TransportSha256 || old.HistoricalBindingSha256 != obligation.HistoricalBindingSha256 ||
            old.HistoricalEvidenceSha256 != obligation.HistoricalEvidenceSha256 || old.EngineId != obligation.EngineId ||
            old.PolicySha256 != obligation.PolicySha256 || old.ImageId != obligation.ImageId ||
            predecessor.EngineId != obligation.EngineId || history.BindingSha256 != obligation.HistoricalBindingSha256 ||
            history.JobIoEvidenceSha256 != obligation.HistoricalEvidenceSha256 ||
            history.Summary.GetProperty("engineId").GetString() != obligation.EngineId ||
            history.Summary.GetProperty("buildQualification").GetProperty("policySha256").GetString() != obligation.PolicySha256)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        await RequireSuccessorReceiptAsync(db, review, identity, cancellation);
        var row = await db.ActivityEvents.AsNoTracking().SingleOrDefaultAsync(e => e.ReferenceType == QualificationExecutionReference &&
            e.ReferenceId == obligation.AttemptId, cancellation)
            ?? throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        var receipt = NativeQualificationExecutionReceipt.Create(failed, row.CreatedUtc);
        if (row.Kind != QualificationExecutionKind || row.ProjectId != project || row.Actor != ActivityActor.HumanOwner ||
            row.Origin != ActivityOrigin.HostObservation || row.SourceSha256 != identity.SourceFingerprint ||
            row.Model is not null || row.ToActor is not null || row.ReferenceSequence is not null ||
            row.PayloadJson != JsonSerializer.Serialize(receipt, QualificationClaimJson) ||
            await db.ActivityEvents.AnyAsync(e => e.ReferenceId == obligation.AttemptId && e.ReferenceType == QualificationClaimReference, cancellation))
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        return (new NativeMissingJournalBinding(identity, predecessor, review.Id, receipt,
            obligation.IdentitySha256, obligation.EngineId, obligation.PolicySha256, obligation.ImageId), obligation);
    }

    internal async Task<NativeMissingJournalPlan> PreviewMissingJournalAsync(NativeOwnerLease lease,
        NativeEvaluationIdentity identity, NativeQualificationExecutionPlan failed, PilotHistoricalInspection history,
        NativeMissingJournalPins pins, CancellationToken cancellation)
    {
        NativeMissingJournalBinding binding;
        NativeDispatchObligation obligation;
        await using (var db = await contexts.CreateDbContextAsync(cancellation))
        await using (var tx = await db.Database.BeginTransactionAsync(cancellation))
        {
            (binding, obligation) = await CaptureMissingJournalBindingAsync(db, lease, identity, failed, history, cancellation);
            await tx.CommitAsync(cancellation);
        }

        var raw = await NativePreviewJob.ObserveMissingJournalAsync(obligation, pins, cancellation);
        var plan = new NativeMissingJournalPlan(binding, pins.BindingSha256, raw);
        plan.RequireIntact(obligation);
        await using (var db = await contexts.CreateDbContextAsync(cancellation))
        await using (var tx = await db.Database.BeginTransactionAsync(cancellation))
        {
            var recaptured = await CaptureMissingJournalBindingAsync(db, lease, identity, failed, history, cancellation);
            if (recaptured.Binding != binding ||
                await db.NativeEvaluationReviews.AnyAsync(r => r.RequestId == plan.Generation, cancellation))
            {
                throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
            }

            RequireMissingJournalAbsent(obligation);
            await tx.CommitAsync(cancellation);
        }

        pins.VerifyFiles();
        return plan;
    }

    // Combined *planning* consent explicitly binds both retirement disposition and
    // new reviewed identity. Executable consent is still a later distinct decision.
    internal async Task<NativeEvaluationReview> CommitMissingJournalAndReviewAsync(NativeOwnerLease lease,
        NativeEvaluationIdentity identity, NativeQualificationExecutionPlan failed, PilotHistoricalInspection history,
        NativeMissingJournalPins pins, NativeMissingJournalPlan expected, string? confirmation, CancellationToken cancellation)
    {
        var observed = await PreviewMissingJournalAsync(lease, identity, failed, history, pins, cancellation);
        if (expected != observed || confirmation != expected.Confirmation)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        NativeEvaluationReview review;
        string dispositionHash;
        await using (var db = await contexts.CreateDbContextAsync(cancellation))
        await using (var tx = await db.Database.BeginTransactionAsync(cancellation))
        {
            var (binding, obligation) = await CaptureMissingJournalBindingAsync(db, lease, identity, failed, history, cancellation);
            if (binding != expected.Binding || pins.BindingSha256 != expected.ObserverBindingSha256)
            {
                throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
            }

            pins.VerifyFiles();
            RequireMissingJournalAbsent(obligation);
            var now = clock.GetUtcNow();
            var disposition = NativeMissingJournalDispositionChecks.Capture(expected, obligation, confirmation, now);
            dispositionHash = disposition.ReceiptSha256;
            var attempt = await db.NativePilotAttempts.SingleAsync(a => a.AttemptId == obligation.AttemptId, cancellation);
            // Persist distinct evidence and clear only the resource fence. Never
            // change the terminal obligation, authorization, or old review rows.
            db.NativeMissingJournalDispositions.Add(disposition);
            attempt.RecordCleanupConfirmation(obligation);
            await SaveAsync(db, cancellation);
            await RequireCleanupClearAsync(db, cancellation);

            review = NativeEvaluationReview.StageSuccessor(identity, expected.Generation, now);
            if (await db.NativeEvaluationReviews.AnyAsync(r => r.IdentitySha256 == review.IdentitySha256 ||
                r.RequestId == review.RequestId, cancellation))
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            // This exact combined owner phrase approves the displayed identity and
            // deterministic generation. The domain transition retains its exact
            // review binding; the durable receipt records the actual human phrase hash.
            review.Acknowledge(identity, review.ReviewConfirmation(), now);
            db.NativeEvaluationReviews.Add(review);
            var receipt = new PostRecoveryReviewReceipt(NativeMissingJournalPlan.Version, obligation.AttemptId,
                dispositionHash, expected.PlanSha256, review.Id, review.RequestId, disposition.ConfirmationSha256);
            ActivityLog.Append(db, ActivityEvent.Create(review.ProjectId, SuccessorKind, now,
                new ActivityDetails(ActivityActor.HumanOwner, ReferenceType: SuccessorReference, ReferenceId: review.Id,
                    SourceSha256: identity.SourceFingerprint, PayloadJson: JsonSerializer.Serialize(receipt, QualificationClaimJson))));
            await SaveAsync(db, cancellation);
            await RequireSuccessorReceiptAsync(db, review, identity, cancellation);
            pins.VerifyFiles();
            RequireMissingJournalAbsent(obligation);
            lease.RequireFor(db);
            cancellation.ThrowIfCancellationRequested();
            await tx.CommitAsync(cancellation);
        }

        // Independent persisted-state readback; never return a capability or claim.
        await using (var db = await contexts.CreateDbContextAsync(cancellation))
        await using (var tx = await db.Database.BeginTransactionAsync(cancellation))
        {
            lease.RequireFor(db);
            await RequireCleanupClearAsync(db, cancellation);
            var saved = await FindReviewAsync(db, ProjectId.Parse(identity.ProjectId), review.Id, cancellation);
            await RequireSuccessorReceiptAsync(db, saved, identity, cancellation);
            saved.RequireReviewed(identity);
            var disposition = await db.NativeMissingJournalDispositions.AsNoTracking()
                .SingleAsync(r => r.AttemptId == expected.Binding.Authorization.AttemptId, cancellation);
            if (disposition.ReceiptSha256 != dispositionHash)
            {
                throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
            }

            await tx.CommitAsync(cancellation);
        }

        return review;
    }

    private static void RequireMissingJournalAbsent(NativeDispatchObligation obligation)
    {
        NativeCleanupObservationCoordinator.RequirePrivateJournalRoot();
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant", "pilot-attempts");
        if (Directory.EnumerateFileSystemEntries(root).Any(path =>
            string.Equals(Path.GetFileName(path), "active", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileName(path), "attempt-" + obligation.AttemptId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DomainException(ErrorCode.PilotNativeCleanupPending);
        }

        var request = NativeCleanupObservationRequest.Create(obligation);
        NativePreviewJob.RequireDispatchAbsent(request);
        NativePreviewJob.RequireRecoveryAbsent(request);
    }

    private static async Task RequirePostRecoveryReviewReceiptAsync(AppDbContext db, NativeEvaluationReview review,
        NativeEvaluationIdentity current, ActivityEvent row, CancellationToken cancellation)
    {
        var receipt = JsonSerializer.Deserialize<PostRecoveryReviewReceipt>(row.PayloadJson, QualificationClaimJson)
            ?? throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        var obligation = await db.NativeDispatchObligations.AsNoTracking().SingleAsync(o => o.AttemptId == receipt.AttemptId, cancellation);
        var disposition = await db.NativeMissingJournalDispositions.AsNoTracking().SingleAsync(r => r.AttemptId == receipt.AttemptId, cancellation);
        var plan = disposition.RequireIntact(obligation);
        var expected = new PostRecoveryReviewReceipt(NativeMissingJournalPlan.Version, obligation.AttemptId, disposition.ReceiptSha256,
            plan.PlanSha256, review.Id, plan.Generation, disposition.ConfirmationSha256);
        if (plan.Binding.Identity != current || receipt != expected || review.RequestId != plan.Generation ||
            row.PayloadJson != JsonSerializer.Serialize(expected, QualificationClaimJson) ||
            await db.NativeCleanupReceipts.AnyAsync(r => r.AttemptId == obligation.AttemptId, cancellation) ||
            !await db.NativePilotAttempts.AnyAsync(a => a.AttemptId == obligation.AttemptId && !a.Historical && !a.CleanupPending, cancellation))
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        var predecessor = await ReadPredecessorAsync(db, current, plan.Binding.Original.PredecessorReviewId, cancellation);
        var failed = await FindReviewAsync(db, review.ProjectId, plan.Binding.FailedReviewId, cancellation);
        var proposal = await db.NativeExecutionProposals.SingleAsync(p => p.Id == obligation.ProposalId, cancellation);
        var admission = await db.NativePilotAdmissions.SingleAsync(a => a.Id == obligation.AdmissionId, cancellation);
        if (predecessor != plan.Binding.Original || failed.RequestId != predecessor.Generation ||
            failed.Identity != current || failed.State != NativeEvaluationReviewState.Reviewed ||
            proposal.ReviewId != failed.Id || proposal.State != NativeEvaluationProposalState.Revoked ||
            !proposal.Matches(failed, current, proposal.RequestId) || proposal.AuthorizationSha256 != obligation.AuthorizationSha256 ||
            admission.ProposalId != proposal.Id || admission.AttemptId != obligation.AttemptId ||
            admission.State != NativePilotAdmissionState.Revoked || admission.ConsentSha256 != obligation.ConsentSha256 ||
            Sha256Hex.Of(admission.TransportJson).Value != obligation.DescriptorSha256 ||
            admission.TransportSha256 != obligation.TransportSha256 ||
            admission.HistoricalBindingSha256 != obligation.HistoricalBindingSha256 ||
            admission.HistoricalEvidenceSha256 != obligation.HistoricalEvidenceSha256)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        await RequireSuccessorReceiptAsync(db, failed, current, cancellation);
        var auth = await db.ActivityEvents.AsNoTracking().SingleAsync(e => e.ReferenceType == QualificationExecutionReference &&
            e.ReferenceId == obligation.AttemptId, cancellation);
        if (auth.Kind != QualificationExecutionKind || auth.Actor != ActivityActor.HumanOwner ||
            auth.Origin != ActivityOrigin.HostObservation || auth.ProjectId != review.ProjectId ||
            auth.SourceSha256 != current.SourceFingerprint || auth.Model is not null || auth.ToActor is not null ||
            auth.ReferenceSequence is not null || auth.PayloadJson != JsonSerializer.Serialize(plan.Binding.Authorization, QualificationClaimJson))
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }
    }
}
