using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

public sealed partial class EfNativeEvaluationLedger
{
    internal async Task<NativeOwnerLease> AcquireNativeOwnerLeaseAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        await using var context = await AdmissionContexts.CreateDbContextAsync(cancellation);
        return NativeOwnerLease.AcquireFor(context);
    }

    internal async Task RequireNativeOwnerLeaseAsync(NativeOwnerLease lease, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        await using var context = await AdmissionContexts.CreateDbContextAsync(cancellation);
        lease.RequireFor(context);
    }

    /// <summary>Commit the conservative claim and independently reread it before returning.
    /// This persistence-only boundary does not grant authority or call a launcher. The future owner
    /// must pass both execution gates before using it and keep the lease through cleanup.</summary>
    internal async Task CommitPossibleLaunchAsync(NativeOwnerLease lease, NativeDispatchObligation obligation,
        INativePilotEvidenceReader pilotEvidence, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        await using (var context = await AdmissionContexts.CreateDbContextAsync(cancellation))
        {
            lease.RequireFor(context);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
            await PersistPossibleLaunchAsync(context, lease, obligation, pilotEvidence, cancellation);
            lease.RequireFor(context);
            cancellation.ThrowIfCancellationRequested();
            await transaction.CommitAsync(cancellation);
        }

        // If cancelled or interrupted after commit, the durable obligation remains pending.
        await VerifyCommittedPossibleLaunchAsync(lease, obligation, cancellation);
    }

    /// <summary>Host-private persistence primitive for a future qualified native owner.
    /// This is NOT an authorization method. The caller must already own the exclusive host
    /// lease and have revalidated all current evidence and passed both execution gates.
    /// No production call site exists while those gates are closed.</summary>
    internal async Task PersistPossibleLaunchAsync(AppDbContext context, NativeOwnerLease lease, NativeDispatchObligation obligation,
        INativePilotEvidenceReader pilotEvidence, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        lease.RequireFor(context);
        obligation.RequireIntact();
        if (context.Database.CurrentTransaction is null || obligation.State != NativeDispatchObligationState.PossibleLaunch)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        await RequireCleanupClearAsync(context, cancellation);
        var admission = await context.NativePilotAdmissions.SingleOrDefaultAsync(a =>
            a.Id == obligation.AdmissionId && a.AttemptId == obligation.AttemptId, cancellation);
        var proposal = await context.NativeExecutionProposals.SingleOrDefaultAsync(p =>
            p.Id == obligation.ProposalId, cancellation);
        if (admission is null || proposal is null || admission.State != NativePilotAdmissionState.Prepared ||
            proposal.State != NativeEvaluationProposalState.Proposed || admission.ProposalId != proposal.Id ||
            admission.ConsentSha256 != obligation.ConsentSha256 ||
            admission.TransportSha256 != obligation.TransportSha256 ||
            admission.DescriptorSha256 != obligation.DescriptorSha256 ||
            Sha256Hex.Of(admission.TransportJson).Value != obligation.DescriptorSha256 ||
            admission.HistoricalBindingSha256 != obligation.HistoricalBindingSha256 ||
            admission.HistoricalEvidenceSha256 != obligation.HistoricalEvidenceSha256 ||
            proposal.AuthorizationSha256 != obligation.AuthorizationSha256 ||
            proposal.Identity.CandidateSha256 != obligation.CandidateSha256 ||
            proposal.Identity.ArchiveSha256 != obligation.ArchiveSha256)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        var review = await FindReviewAsync(context, new ProjectId(proposal.Identity.ProjectId), proposal.ReviewId, cancellation);
        var fresh = await ReadAdmissionAsync(context, proposal, review, obligation.AttemptId, pilotEvidence, cancellation);
        if (!admission.Matches(proposal, admission.RequestId, fresh.Consent, fresh.Transport) ||
            NativeDispatchObligation.Capture(admission, proposal, fresh.HistoricalSummary, AdmissionClock.GetUtcNow()).IdentitySha256 != obligation.IdentitySha256)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        lease.RequireFor(context);
        var attempt = await context.NativePilotAttempts.SingleOrDefaultAsync(a => a.AttemptId == obligation.AttemptId, cancellation)
            ?? throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        attempt.MarkPossibleLaunch(obligation);
        context.NativeDispatchObligations.Add(obligation);
        await SaveAsync(context, cancellation);
        lease.RequireFor(context);
        // The exclusive caller owns commit. No native launch can precede durable commit.
    }

    /// <summary>Independent committed-state check, not an execution grant. Called only while the same
    /// owner lease remains held. A tracked or rolled-back entity cannot establish possible-launch ownership.</summary>
    internal async Task VerifyCommittedPossibleLaunchAsync(NativeOwnerLease lease, NativeDispatchObligation obligation,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        obligation.RequireIntact();
        await using var context = await AdmissionContexts.CreateDbContextAsync(cancellation);
        lease.RequireFor(context);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var saved = await context.NativeDispatchObligations.AsNoTracking()
            .SingleOrDefaultAsync(o => o.AttemptId == obligation.AttemptId, cancellation);
        if (saved is null || saved.State != NativeDispatchObligationState.PossibleLaunch ||
            saved.IdentitySha256 != obligation.IdentitySha256)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        saved.RequireIntact();
        if (!await context.NativePilotAttempts.AnyAsync(a => a.AttemptId == saved.AttemptId && !a.Historical && a.CleanupPending, cancellation) ||
            !await context.NativePilotAdmissions.AnyAsync(a => a.Id == saved.AdmissionId && a.AttemptId == saved.AttemptId &&
                a.ProposalId == saved.ProposalId && a.ConsentSha256 == saved.ConsentSha256 &&
                a.DescriptorSha256 == saved.DescriptorSha256 && a.TransportSha256 == saved.TransportSha256 &&
                a.HistoricalBindingSha256 == saved.HistoricalBindingSha256 &&
                a.HistoricalEvidenceSha256 == saved.HistoricalEvidenceSha256 &&
                a.State == NativePilotAdmissionState.Prepared, cancellation) ||
            !await context.NativeExecutionProposals.AnyAsync(p => p.Id == saved.ProposalId &&
                p.AuthorizationSha256 == saved.AuthorizationSha256 &&
                p.State == NativeEvaluationProposalState.Proposed, cancellation))
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        lease.RequireFor(context);
        cancellation.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellation);
    }

    /// <summary>Read-only recovery inventory; exact identity verification does not imply cleanup.</summary>
    public async Task<IReadOnlyList<NativeDispatchObligation>> ReadPendingDispatchObligationsAsync(CancellationToken cancellation)
    {
        await using var context = await AdmissionContexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var obligations = await context.NativeDispatchObligations.AsNoTracking().OrderBy(o => o.AttemptId).ToListAsync(cancellation);
        var receipts = await context.NativeCleanupReceipts.AsNoTracking().ToDictionaryAsync(r => r.AttemptId, cancellation);
        var dispositions = await context.NativeMissingJournalDispositions.AsNoTracking().ToDictionaryAsync(r => r.AttemptId, cancellation);
        if (receipts.Keys.Concat(dispositions.Keys).Distinct(StringComparer.Ordinal).Count() != receipts.Count + dispositions.Count ||
            receipts.Keys.Concat(dispositions.Keys).Any(id => obligations.All(o => o.AttemptId != id)))
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        var pending = new List<NativeDispatchObligation>();
        foreach (var obligation in obligations)
        {
            obligation.RequireIntact();
            var archived = receipts.TryGetValue(obligation.AttemptId, out var receipt);
            var missing = dispositions.TryGetValue(obligation.AttemptId, out var disposition);
            if (archived || missing)
            {
                receipt?.RequireIntact(obligation);
                disposition?.RequireIntact(obligation);
                if (!await context.NativePilotAttempts.AnyAsync(a => a.AttemptId == obligation.AttemptId &&
                    !a.Historical && !a.CleanupPending, cancellation))
                {
                    throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
                }
            }
            else
            {
                if (!await context.NativePilotAttempts.AnyAsync(a => a.AttemptId == obligation.AttemptId &&
                    !a.Historical && a.CleanupPending, cancellation))
                {
                    throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
                }

                pending.Add(obligation);
            }
        }

        await transaction.CommitAsync(cancellation);
        return pending.AsReadOnly();
    }
}
