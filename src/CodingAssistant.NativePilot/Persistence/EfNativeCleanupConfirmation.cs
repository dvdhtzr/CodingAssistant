using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Infrastructure.Execution;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

public sealed partial class EfNativeEvaluationLedger
{
    // Only the unregistered owner-local observer coordinator calls this production path.
    // Recheck current pins, job absence and exact terminal identity inside the write transaction.
    internal async Task<NativeCleanupReceipt> CommitCleanupConfirmationAsync(NativeOwnerLease lease,
        NativeCleanupObservationRequest request, NativeCleanupObservation observation, NativeCleanupObservationPins pins,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        await using var context = await AdmissionContexts.CreateDbContextAsync(cancellation);
        lease.RequireFor(context);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        pins.VerifyFiles();
        NativePreviewJob.RequireDispatchAbsent(request);
        NativePreviewJob.RequireRecoveryAbsent(request);
        var receipt = await PersistCleanupConfirmationAsync(context, lease, request, observation, pins.BindingSha256, cancellation);
        pins.VerifyFiles();
        NativePreviewJob.RequireDispatchAbsent(request);
        NativePreviewJob.RequireRecoveryAbsent(request);
        lease.RequireFor(context);
        cancellation.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellation);
        return receipt;
    }

    // Transactional storage primitive; not provenance or a general-purpose confirmation endpoint.
    // Tests exercise it with synthetic metadata only. No production caller other than the wrapper above.
    internal async Task<NativeCleanupReceipt> PersistCleanupConfirmationAsync(AppDbContext context, NativeOwnerLease lease,
        NativeCleanupObservationRequest request, NativeCleanupObservation observation, string observerBindingSha256,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        lease.RequireFor(context);
        if (context.Database.CurrentTransaction is null)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        var obligation = await RequireTerminalCleanupIdentityAsync(context, request.AttemptId, cancellation, allowConfirmed: true);
        request.RequireSame(NativeCleanupObservationRequest.Create(obligation));
        var candidate = NativeCleanupReceiptChecks.Capture(request, observation, observerBindingSha256, AdmissionClock.GetUtcNow());
        candidate.RequireIntact(obligation);
        var prior = await context.NativeCleanupReceipts.SingleOrDefaultAsync(r => r.AttemptId == request.AttemptId, cancellation);
        if (prior is not null)
        {
            prior.RequireIntact(obligation);
            if (!prior.Matches(candidate))
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            return prior;
        }

        var attempt = await context.NativePilotAttempts.SingleAsync(a => a.AttemptId == request.AttemptId, cancellation);
        attempt.RecordCleanupConfirmation(obligation);
        context.NativeCleanupReceipts.Add(candidate);
        lease.RequireFor(context);
        await SaveAsync(context, cancellation);
        lease.RequireFor(context);
        return candidate;
    }

    // Never infer cleanup from a cleared flag alone or from the existence of an unvalidated receipt.
    private static Task RequireNativeCleanupClearAsync(AppDbContext context, CancellationToken cancellation) =>
        RequireNativeCleanupEvidenceExceptAsync(context, null, cancellation);

    private static async Task RequireNativeCleanupEvidenceExceptAsync(AppDbContext context, string? exactPossibleLaunch,
        CancellationToken cancellation)
    {
        if (await context.NativePilotAttempts.AnyAsync(a => a.CleanupPending && a.AttemptId != exactPossibleLaunch, cancellation))
        {
            throw new DomainException(ErrorCode.PilotNativeCleanupPending);
        }

        var obligations = await context.NativeDispatchObligations.AsNoTracking().ToListAsync(cancellation);
        var receipts = await context.NativeCleanupReceipts.AsNoTracking().ToDictionaryAsync(r => r.AttemptId, cancellation);
        var dispositions = await context.NativeMissingJournalDispositions.AsNoTracking().ToDictionaryAsync(r => r.AttemptId, cancellation);
        var excluded = 0;
        foreach (var obligation in obligations)
        {
            if (obligation.AttemptId == exactPossibleLaunch)
            {
                obligation.RequireIntact();
                if (obligation.State != NativeDispatchObligationState.PossibleLaunch ||
                    receipts.ContainsKey(obligation.AttemptId) || dispositions.ContainsKey(obligation.AttemptId) ||
                    !await context.NativePilotAttempts.AnyAsync(a => a.AttemptId == obligation.AttemptId &&
                        !a.Historical && a.CleanupPending, cancellation))
                {
                    throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
                }

                excluded++;
                continue;
            }

            var archived = receipts.TryGetValue(obligation.AttemptId, out var receipt);
            var missing = dispositions.TryGetValue(obligation.AttemptId, out var disposition);
            if (archived == missing)
            {
                throw new DomainException(archived ? ErrorCode.PilotNativeRecoveryIdentityInvalid : ErrorCode.PilotNativeCleanupPending);
            }

            receipt?.RequireIntact(obligation);
            disposition?.RequireIntact(obligation);
            if (!await context.NativePilotAttempts.AnyAsync(a => a.AttemptId == obligation.AttemptId &&
                !a.Historical && !a.CleanupPending, cancellation))
            {
                throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
            }
        }

        if (receipts.Count + dispositions.Count + excluded != obligations.Count ||
            (exactPossibleLaunch is not null && excluded != 1))
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }
    }
}
