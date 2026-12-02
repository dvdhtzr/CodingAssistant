using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

public sealed partial class EfNativeEvaluationLedger
{
    /// <summary>Host-private persistence primitive for a future qualified native owner.
    /// This is NOT an authorization method. The caller must already own the exclusive host
    /// lease and have revalidated all current evidence and passed both execution gates.
    /// No production call site exists while those gates are closed.</summary>
    internal static async Task PersistPossibleLaunchAsync(AppDbContext context, NativeDispatchObligation obligation,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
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

        var attempt = await context.NativePilotAttempts.SingleOrDefaultAsync(a => a.AttemptId == obligation.AttemptId, cancellation)
            ?? throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        attempt.MarkPossibleLaunch(obligation);
        context.NativeDispatchObligations.Add(obligation);
        await SaveAsync(context, cancellation);
        // The exclusive caller owns commit. No native launch can precede durable commit.
    }

    /// <summary>Read-only recovery inventory; exact identity verification does not imply cleanup.</summary>
    public async Task<IReadOnlyList<NativeDispatchObligation>> ReadPendingDispatchObligationsAsync(CancellationToken cancellation)
    {
        await using var context = await AdmissionContexts.CreateDbContextAsync(cancellation);
        var obligations = await context.NativeDispatchObligations.AsNoTracking().OrderBy(o => o.AttemptId).ToListAsync(cancellation);
        foreach (var obligation in obligations)
        {
            obligation.RequireIntact();
        }

        return obligations.AsReadOnly();
    }
}
