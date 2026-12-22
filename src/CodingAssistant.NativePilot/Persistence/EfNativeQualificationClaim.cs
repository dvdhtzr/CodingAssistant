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
    private const string QualificationClaimKind = "NativeQualificationClaimRehearsed";
    private const string QualificationClaimReference = "NativeQualificationClaimRehearsal";
    private static readonly JsonSerializerOptions QualificationClaimJson = new(JsonSerializerDefaults.Web);

    // Persistence integration for disposable owner-host qualification tests only.
    // No production registration, launch, executable grant or cleanup discharge.
    // Confirmation, exact current plan, append-only receipt and the existing possible-launch
    // obligation are checked/written within ONE transaction under the original owner lease.
    internal async Task<NativeQualificationClaimReceipt> RehearseQualificationClaimAsync(NativeOwnerLease lease,
        ProjectId project, NativeQualificationClaimPreview preview, string? confirmation, NativeQualificationPins pins,
        INativePilotEvidenceReader pilotEvidence, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        NativeQualificationClaimReceipt receipt;
        NativeDispatchObligation obligation;
        await using (var context = await AdmissionContexts.CreateDbContextAsync(cancellation))
        {
            lease.RequireFor(context);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
            var captured = await CaptureQualificationPlanAsync(context, lease, project, preview.Plan.ProposalId,
                preview.Plan.AdmissionId, preview.Plan.ExpectedOutcome, pins, pilotEvidence, cancellation);
            preview.RequireExact(captured.Plan, confirmation);
            obligation = captured.Recovery;
            if (await context.ActivityEvents.AnyAsync(e => e.ReferenceType == QualificationClaimReference &&
                e.ReferenceId == obligation.AttemptId, cancellation))
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            var now = AdmissionClock.GetUtcNow().ToUniversalTime();
            receipt = NativeQualificationClaimReceipt.Create(preview, now);
            ActivityLog.Append(context, ActivityEvent.Create(project, QualificationClaimKind, now,
                new ActivityDetails(ActivityActor.Host, ReferenceType: QualificationClaimReference,
                    ReferenceId: obligation.AttemptId, SourceSha256: captured.Plan.Identity.SourceFingerprint,
                    PayloadJson: JsonSerializer.Serialize(receipt, QualificationClaimJson))));
            // SaveAsync inside PersistPossibleLaunchAsync flushes the observation and the existing
            // independent obligation together. A failure rolls back both, including cleanup debt.
            await PersistPossibleLaunchAsync(context, lease, obligation, pilotEvidence, cancellation);
            pins.VerifyFiles();
            lease.RequireFor(context);
            cancellation.ThrowIfCancellationRequested();
            await transaction.CommitAsync(cancellation);
        }

        // Cancellation after commit conservatively leaves debt. Nothing retries or auto-clears it.
        await VerifyCommittedPossibleLaunchAsync(lease, obligation, cancellation);
        await VerifyQualificationClaimReceiptAsync(lease, preview, receipt, pins, cancellation);
        return receipt;
    }

    internal async Task VerifyQualificationClaimReceiptAsync(NativeOwnerLease lease, NativeQualificationClaimPreview preview,
        NativeQualificationClaimReceipt receipt, NativeQualificationPins pins, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        await using var context = await AdmissionContexts.CreateDbContextAsync(cancellation);
        lease.RequireFor(context);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        pins.VerifyFiles();
        var database = context.Database.GetDbConnection().DataSource;
        var hostBinding = CanonicalJson.Hash(new { pins.BindingSha256, DatabasePath = Path.GetFullPath(database) }).Value;
        if (hostBinding != preview.Plan.HostBindingSha256)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        var attemptId = preview.Plan.AttemptId;
        var project = new ProjectId(preview.Plan.Identity.ProjectId);
        var rows = await context.ActivityEvents.AsNoTracking().Where(e => e.ReferenceType == QualificationClaimReference &&
            e.ReferenceId == attemptId).Take(2).ToListAsync(cancellation);
        var obligation = await context.NativeDispatchObligations.AsNoTracking()
            .SingleOrDefaultAsync(o => o.AttemptId == attemptId, cancellation);
        if (rows.Count != 1 || obligation is null)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        obligation.RequireIntact();
        var row = rows[0];
        var expected = NativeQualificationClaimReceipt.Create(preview, row.CreatedUtc);
        if (receipt != expected || row.ProjectId != project || row.Kind != QualificationClaimKind ||
            row.Actor != ActivityActor.Host || row.Origin != ActivityOrigin.HostObservation ||
            row.SourceSha256 != preview.Plan.Identity.SourceFingerprint || row.Model is not null ||
            row.ToActor is not null || row.ReferenceSequence is not null ||
            row.PayloadJson != JsonSerializer.Serialize(expected, QualificationClaimJson) ||
            obligation.State != NativeDispatchObligationState.PossibleLaunch ||
            obligation.IdentitySha256 != preview.Plan.RecoveryIdentitySha256 ||
            !await context.NativePilotAttempts.AnyAsync(a => a.AttemptId == attemptId && !a.Historical &&
                a.CleanupPending, cancellation) ||
            !await context.NativePilotAdmissions.AnyAsync(a => a.Id == obligation.AdmissionId &&
                a.AttemptId == attemptId && a.ProposalId == obligation.ProposalId &&
                a.ConsentSha256 == obligation.ConsentSha256 && a.TransportSha256 == obligation.TransportSha256 &&
                a.DescriptorSha256 == obligation.DescriptorSha256 && a.State == NativePilotAdmissionState.Prepared, cancellation) ||
            !await context.NativeExecutionProposals.AnyAsync(p => p.Id == obligation.ProposalId &&
                p.AuthorizationSha256 == obligation.AuthorizationSha256 && p.State == NativeEvaluationProposalState.Proposed,
                cancellation))
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        pins.VerifyFiles();
        lease.RequireFor(context);
        cancellation.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellation);
    }
}
