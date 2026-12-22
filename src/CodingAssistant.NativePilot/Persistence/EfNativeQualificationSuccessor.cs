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
    private const string SuccessorKind = "NativeQualificationSuccessorApproved";
    private const string SuccessorReference = "NativeQualificationSuccessor";
    private sealed record SuccessorReceipt(NativeQualificationSuccessorBinding Binding, string PlanSha256, string ReviewId,
        string ConfirmationSha256);

    internal async Task<NativeQualificationSuccessorPlan> PreviewSuccessorAsync(NativeOwnerLease lease,
        NativeEvaluationIdentity identity, PilotHistoricalInspection history, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        lease.RequireFor(db);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var plan = await CaptureSuccessorAsync(db, identity, history, cancellation);
        lease.RequireFor(db);
        await transaction.CommitAsync(cancellation);
        return plan;
    }

    internal async Task<NativeEvaluationReview> StageSuccessorAsync(NativeOwnerLease lease,
        NativeEvaluationIdentity identity, PilotHistoricalInspection history, NativeQualificationSuccessorPlan expected,
        string? confirmation, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        lease.RequireFor(db);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var plan = await CaptureSuccessorAsync(db, identity, history, cancellation);
        if (expected != plan || confirmation != plan.Confirmation)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var now = clock.GetUtcNow();
        var review = NativeEvaluationReview.StageSuccessor(identity, plan.Binding.Generation, now);
        var receipt = new SuccessorReceipt(plan.Binding, plan.PlanSha256, review.Id, Sha256Hex.Of(confirmation!).Value);
        db.NativeEvaluationReviews.Add(review);
        ActivityLog.Append(db, ActivityEvent.Create(review.ProjectId, SuccessorKind, now,
            new ActivityDetails(ActivityActor.HumanOwner, ReferenceType: SuccessorReference, ReferenceId: review.Id,
                SourceSha256: identity.SourceFingerprint, PayloadJson: JsonSerializer.Serialize(receipt, QualificationClaimJson))));
        await SaveAsync(db, cancellation);
        lease.RequireFor(db);
        cancellation.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellation);
        return review;
    }

    private async Task<NativeQualificationSuccessorPlan> CaptureSuccessorAsync(AppDbContext db,
        NativeEvaluationIdentity identity, PilotHistoricalInspection history, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        var current = await ReadCurrentAsync(db, ProjectId.Parse(identity.ProjectId), identity.RunId,
            identity.BehavioralReviewId, cancellation);
        if (current != identity || !Sha256Hex.IsValid(current.CoverageAuthoritySha256))
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        await RequireCleanupClearAsync(db, cancellation);
        if (await db.NativeExecutionProposals.AnyAsync(p => p.State == NativeEvaluationProposalState.Proposed, cancellation) ||
            await db.NativePilotAdmissions.AnyAsync(a => a.State == NativePilotAdmissionState.Prepared, cancellation))
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        var originalHash = CanonicalJson.Hash(identity).Value;
        var predecessor = await db.NativeEvaluationReviews.SingleOrDefaultAsync(r => r.IdentitySha256 == originalHash, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var binding = await ReadPredecessorAsync(db, identity, predecessor.Id, cancellation);
        var generationHash = NativeEvaluationReview.SuccessorIdentityHash(identity, binding.Generation);
        if (await db.NativeEvaluationReviews.AnyAsync(r => r.IdentitySha256 == generationHash ||
            r.RequestId == binding.Generation, cancellation))
        {
            throw new DomainException(ErrorCode.IdempotencyConflict);
        }

        // Revalidate the original descriptor and consent against fresh pinned historical
        // evidence. The inspector independently checks the current engine, journal and
        // absence of all qualification-labelled containers. Never revive the admission.
        var admission = await db.NativePilotAdmissions.SingleAsync(a => a.Id == binding.PredecessorAdmissionId, cancellation);
        var summary = history.Summary;
        PilotQualificationEvidence.Validate(summary);
        var build = summary.GetProperty("buildQualification");
        var policy = build.GetProperty("policy");
        using var descriptor = JsonDocument.Parse(admission.TransportJson);
        var selection = new PilotTransportSelection(admission.AttemptId, identity.AdmissionSha256, identity.CandidateSha256,
            identity.ArchiveSha256, summary.GetProperty("dispatchEvidenceSha256").GetString()!,
            build.GetProperty("policySha256").GetString()!, policy.GetProperty("adapterSha256").GetString()!,
            identity.EvaluatorSha256, summary.GetProperty("engineId").GetString()!, identity.SourceFingerprint,
            descriptor.RootElement.GetProperty("assetCount").GetInt32());
        var transport = PilotTransportPreview.Validate(admission.TransportJson, selection);
        var consent = PilotConsentPreview.Prepare(new PilotConsentBinding(ProjectId.Parse(identity.ProjectId),
            binding.PredecessorProposalId, binding.PredecessorAuthorizationSha256, history.BindingSha256,
            history.JobIoEvidenceSha256, identity.LineageSha256, identity.ReviewSha256, identity.ProfileSha256),
            selection, transport, summary);
        if (history.BindingSha256 != binding.HistoricalBindingSha256 || history.JobIoEvidenceSha256 != binding.HistoricalEvidenceSha256 ||
            selection.EngineId != binding.EngineId || transport.DescriptorSha256 != binding.PredecessorDescriptorSha256 ||
            transport.TransportSha256 != binding.PredecessorTransportSha256 || consent.ConsentSha256 != binding.PredecessorConsentSha256)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        return new NativeQualificationSuccessorPlan(binding);
    }

    // Reconstruct the terminal predecessor on every successor review/proposal/transport
    // transition. The original review hash and all original records remain intact.
    internal static async Task<NativeQualificationSuccessorBinding> ReadPredecessorAsync(AppDbContext db,
        NativeEvaluationIdentity identity, string predecessorId, CancellationToken cancellation)
    {
        var project = ProjectId.Parse(identity.ProjectId);
        var original = await FindReviewAsync(db, project, predecessorId, cancellation);
        var proposal = await db.NativeExecutionProposals.SingleOrDefaultAsync(p => p.ReviewId == original.Id, cancellation);
        if (original.IsSuccessor() || original.Identity != identity ||
            original.IdentitySha256 != CanonicalJson.Hash(identity).Value || original.State != NativeEvaluationReviewState.Reviewed ||
            proposal is null || proposal.State != NativeEvaluationProposalState.Revoked ||
            !proposal.Matches(original, identity, proposal.RequestId))
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        var admission = await db.NativePilotAdmissions.SingleOrDefaultAsync(a => a.ProposalId == proposal.Id, cancellation);
        if (admission is null || admission.State != NativePilotAdmissionState.Revoked ||
            !HexId.IsValid(admission.AttemptId) || !Sha256Hex.IsValid(admission.ConsentSha256) ||
            !Sha256Hex.IsValid(admission.TransportSha256) || !Sha256Hex.IsValid(admission.HistoricalBindingSha256) ||
            !Sha256Hex.IsValid(admission.HistoricalEvidenceSha256) || Sha256Hex.Of(admission.TransportJson).Value != admission.DescriptorSha256)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        var attempt = admission.AttemptId;
        if (!await db.NativePilotAttempts.AnyAsync(a => a.AttemptId == attempt && !a.Historical && !a.CleanupPending, cancellation) ||
            await db.NativeDispatchObligations.AnyAsync(o => o.AttemptId == attempt || o.ProposalId == proposal.Id, cancellation) ||
            await db.NativeCleanupReceipts.AnyAsync(r => r.AttemptId == attempt, cancellation) ||
            await db.ActivityEvents.AnyAsync(e => e.ReferenceId == attempt &&
                (e.ReferenceType == QualificationClaimReference || e.ReferenceType == QualificationExecutionReference ||
                 e.Kind == QualificationClaimKind || e.Kind == QualificationExecutionKind), cancellation))
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        using var descriptor = JsonDocument.Parse(admission.TransportJson);
        var engine = descriptor.RootElement.GetProperty("engineId").GetString()!;
        if (string.IsNullOrWhiteSpace(engine))
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        return new NativeQualificationSuccessorBinding(NativeQualificationSuccessorPlan.CurrentVersion, project.Value,
            original.IdentitySha256, original.Id, proposal.Id, admission.Id, attempt, proposal.AuthorizationSha256,
            admission.ConsentSha256, admission.DescriptorSha256, admission.TransportSha256, admission.HistoricalBindingSha256,
            admission.HistoricalEvidenceSha256, engine, NativeQualificationSuccessorPlan.GenerationFor(identity, original.Id));
    }

    internal static async Task RequireSuccessorReceiptAsync(AppDbContext db, NativeEvaluationReview review,
        NativeEvaluationIdentity current, CancellationToken cancellation)
    {
        if (!review.IsSuccessor())
        {
            if (review.IdentitySha256 != CanonicalJson.Hash(current).Value)
            {
                throw new DomainException(ErrorCode.SourceScopeChanged);
            }

            return;
        }

        var rows = await db.ActivityEvents.AsNoTracking().Where(e => e.ReferenceType == SuccessorReference &&
            e.ReferenceId == review.Id).Take(2).ToListAsync(cancellation);
        if (rows.Count != 1)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        var row = rows[0];
        if (row.ProjectId != review.ProjectId || row.Kind != SuccessorKind || row.Actor != ActivityActor.HumanOwner ||
            row.Origin != ActivityOrigin.HostObservation || row.SourceSha256 != current.SourceFingerprint ||
            row.Model is not null || row.ToActor is not null || row.ReferenceSequence is not null)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        using var payload = JsonDocument.Parse(row.PayloadJson);
        if (payload.RootElement.TryGetProperty("version", out var version) &&
            version.GetString() == NativeMissingJournalPlan.Version)
        {
            await RequirePostRecoveryReviewReceiptAsync(db, review, current, row, cancellation);
            return;
        }

        var receipt = JsonSerializer.Deserialize<SuccessorReceipt>(row.PayloadJson, QualificationClaimJson)
            ?? throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        var binding = await ReadPredecessorAsync(db, current, receipt.Binding.PredecessorReviewId, cancellation);
        var plan = new NativeQualificationSuccessorPlan(binding);
        var expected = new SuccessorReceipt(binding, plan.PlanSha256, review.Id, Sha256Hex.Of(plan.Confirmation).Value);
        if (receipt != expected || binding.Generation != review.RequestId || row.ProjectId != review.ProjectId ||
            row.Kind != SuccessorKind || row.Actor != ActivityActor.HumanOwner || row.Origin != ActivityOrigin.HostObservation ||
            row.SourceSha256 != current.SourceFingerprint || row.Model is not null || row.ToActor is not null ||
            row.ReferenceSequence is not null || row.PayloadJson != JsonSerializer.Serialize(expected, QualificationClaimJson))
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }
    }
}
