using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

public sealed partial class EfNativeEvaluationLedger
{
    /// <summary>Read-only preflight for an interrupted exact attempt. A surviving admission must be
    /// terminal and match the independent obligation; an orphan must have no competing admission.
    /// Neither this transaction nor structural observation validation can discharge cleanup.</summary>
    internal async Task<NativeCleanupObservationRequest> CaptureCleanupRequestAsync(NativeOwnerLease lease,
        string attemptId, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        _ = HexId.Require(attemptId);
        await using var context = await AdmissionContexts.CreateDbContextAsync(cancellation);
        lease.RequireFor(context);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var obligation = await RequireTerminalCleanupIdentityAsync(context, attemptId, cancellation);
        var request = NativeCleanupObservationRequest.Create(obligation);
        lease.RequireFor(context);
        cancellation.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellation);
        return request;
    }

    internal async Task RevalidateCleanupRequestAsync(NativeOwnerLease lease, NativeCleanupObservationRequest request,
        CancellationToken cancellation)
    {
        var current = await CaptureCleanupRequestAsync(lease, request.AttemptId, cancellation);
        request.RequireSame(current);
    }

    private static async Task<NativeDispatchObligation> RequireTerminalCleanupIdentityAsync(AppDbContext context,
        string attemptId, CancellationToken cancellation, bool allowConfirmed = false)
    {
        var obligation = await context.NativeDispatchObligations.AsNoTracking()
            .SingleOrDefaultAsync(o => o.AttemptId == attemptId, cancellation)
            ?? throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        obligation.RequireIntact();
        if (obligation.State != NativeDispatchObligationState.Interrupted)
        {
            throw new DomainException(ErrorCode.PilotNativeCleanupNotTerminal);
        }

        var attempt = await context.NativePilotAttempts.AsNoTracking().SingleOrDefaultAsync(a => a.AttemptId == attemptId, cancellation);
        var receipt = await context.NativeCleanupReceipts.AsNoTracking().SingleOrDefaultAsync(r => r.AttemptId == attemptId, cancellation);
        if (await context.NativeMissingJournalDispositions.AnyAsync(r => r.AttemptId == attemptId, cancellation) ||
            attempt is null || attempt.Historical || (receipt is null && !attempt.CleanupPending) ||
            (receipt is not null && (!allowConfirmed || attempt.CleanupPending)))
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        receipt?.RequireIntact(obligation);

        var admissions = await context.NativePilotAdmissions.AsNoTracking()
            .Where(a => a.Id == obligation.AdmissionId || a.AttemptId == attemptId || a.ProposalId == obligation.ProposalId)
            .ToListAsync(cancellation);
        if (admissions.Count > 1)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        if (admissions.Count == 1)
        {
            var admission = admissions[0];
            if (admission.Id != obligation.AdmissionId || admission.AttemptId != attemptId ||
                admission.ProposalId != obligation.ProposalId || admission.ConsentSha256 != obligation.ConsentSha256 ||
                admission.DescriptorSha256 != obligation.DescriptorSha256 ||
                Sha256Hex.Of(admission.TransportJson).Value != obligation.DescriptorSha256 ||
                admission.TransportSha256 != obligation.TransportSha256 ||
                admission.HistoricalBindingSha256 != obligation.HistoricalBindingSha256 ||
                admission.HistoricalEvidenceSha256 != obligation.HistoricalEvidenceSha256)
            {
                throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
            }

            if (admission.State is not (NativePilotAdmissionState.Revoked or NativePilotAdmissionState.Interrupted))
            {
                throw new DomainException(ErrorCode.PilotNativeCleanupNotTerminal);
            }
        }

        // The original proposal may be absent after project deletion. If present, it must
        // also be terminal and bind the same authorization, source archive and candidate.
        var proposal = await context.NativeExecutionProposals.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == obligation.ProposalId, cancellation);
        if (proposal is not null)
        {
            if (proposal.AuthorizationSha256 != obligation.AuthorizationSha256 ||
                proposal.Identity.ArchiveSha256 != obligation.ArchiveSha256 ||
                proposal.Identity.CandidateSha256 != obligation.CandidateSha256)
            {
                throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
            }

            if (proposal.State == NativeEvaluationProposalState.Proposed)
            {
                throw new DomainException(ErrorCode.PilotNativeCleanupNotTerminal);
            }
        }

        return obligation;
    }
}
