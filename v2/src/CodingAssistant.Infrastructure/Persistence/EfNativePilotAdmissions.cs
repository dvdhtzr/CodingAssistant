using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

public sealed partial class EfNativeEvaluationLedger
{
    /// <summary>Host-only preparation. The trusted host selects the attempt ID and provides read-only evidence.
    /// The transaction never grants execution, launches a process or confirms cleanup.</summary>
    public async Task<NativePilotAdmission> PrepareAdmissionAsync(ProjectId projectId, string proposalId, string requestId,
        string attemptId, INativePilotEvidenceReader pilotEvidence, CancellationToken cancellation)
    {
        _ = HexId.Require(requestId);
        _ = HexId.Require(attemptId);
        await using var context = await AdmissionContexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var (proposal, review) = await FindProposalAsync(context, projectId, proposalId, cancellation);
        var captured = await ReadAdmissionAsync(context, proposal, review, attemptId, pilotEvidence, cancellation);
        await RequireCleanupClearAsync(context, cancellation);

        var existing = await context.NativePilotAdmissions.SingleOrDefaultAsync(a => a.RequestId == requestId, cancellation);
        if (existing is not null)
        {
            if (!existing.Matches(proposal, requestId, captured.Consent, captured.Transport))
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            await RequireReservedAttemptAsync(context, attemptId, cancellation);
            await transaction.CommitAsync(cancellation);
            return existing;
        }

        if (await context.NativePilotAdmissions.AnyAsync(a => a.ProposalId == proposalId, cancellation))
        {
            throw new DomainException(ErrorCode.IdempotencyConflict);
        }

        if (await context.NativePilotAttempts.AnyAsync(a => a.AttemptId == attemptId, cancellation))
        {
            throw new DomainException(ErrorCode.PilotAdmissionAttemptReused);
        }

        await ExcludeHistoryAsync(context, captured.HistoricalAttempts, cancellation);
        var admission = NativePilotAdmission.Prepare(proposal, requestId, captured.Consent, captured.Transport, AdmissionClock.GetUtcNow());
        context.NativePilotAttempts.Add(NativePilotAttempt.Reserve(attemptId));
        context.NativePilotAdmissions.Add(admission);
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
        return admission;
    }

    // This entrypoint cannot create a claim while either execution gate remains closed.
    // Do not add launch or lease acquisition here until a separately qualified owner path exists.
    public Task BeginDispatchClosedAsync(ProjectId projectId, string admissionId, string? confirmation,
        INativePilotEvidenceReader pilotEvidence, CancellationToken cancellation) =>
        AuthorizeAdmissionClosedAsync(projectId, admissionId, confirmation, pilotEvidence, cancellation);

    public async Task AuthorizeAdmissionClosedAsync(ProjectId projectId, string admissionId, string? confirmation,
        INativePilotEvidenceReader pilotEvidence, CancellationToken cancellation)
    {
        _ = HexId.Require(admissionId);
        await using var context = await AdmissionContexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var admission = await context.NativePilotAdmissions.SingleOrDefaultAsync(a => a.Id == admissionId &&
            context.NativeExecutionProposals.Any(p => p.Id == a.ProposalId &&
                context.NativeEvaluationReviews.Any(r => r.Id == p.ReviewId && r.ProjectId == projectId)), cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var (proposal, review) = await FindProposalAsync(context, projectId, admission.ProposalId, cancellation);
        var captured = await ReadAdmissionAsync(context, proposal, review, admission.AttemptId, pilotEvidence, cancellation);
        await RequireCleanupClearAsync(context, cancellation);
        await RequireReservedAttemptAsync(context, admission.AttemptId, cancellation);
        if (!admission.Matches(proposal, admission.RequestId, captured.Consent, captured.Transport))
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        captured.Consent.AuthorizeClosed(captured.Consent.Binding, confirmation);
        throw new DomainException(ErrorCode.EvaluationExecutionAdapterNotQualified);
    }

    private sealed record CapturedAdmission(PilotConsentPreview Consent, PilotTransportPreview Transport,
        IReadOnlySet<string> HistoricalAttempts, JsonElement HistoricalSummary);

    private async Task<CapturedAdmission> ReadAdmissionAsync(AppDbContext context, NativeExecutionProposal proposal,
        NativeEvaluationReview review, string attemptId, INativePilotEvidenceReader pilotEvidence, CancellationToken cancellation)
    {
        var snapshot = await CaptureTransportAsync(context, proposal, review, cancellation);
        var current = snapshot.Identity;
        var evidence = await pilotEvidence.ReadAsync(context, proposal.Id, attemptId, cancellation);
        if (evidence is null || evidence.Snapshot != snapshot || !Sha256Hex.IsValid(evidence.HistoricalBindingSha256))
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        var historical = evidence.HistoricalSummary;
        PilotQualificationEvidence.Validate(historical);
        PilotHistoricalAttempts.RequireFresh(historical, attemptId);
        var build = historical.GetProperty("buildQualification");
        var policy = build.GetProperty("policy");
        if (policy.GetProperty("evaluatorSha256").GetString() != current.EvaluatorSha256)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        var assetCount = snapshot.AssetCount;
        var selection = new PilotTransportSelection(attemptId, current.AdmissionSha256, current.CandidateSha256,
            current.ArchiveSha256, historical.GetProperty("dispatchEvidenceSha256").GetString()!,
            build.GetProperty("policySha256").GetString()!, policy.GetProperty("adapterSha256").GetString()!,
            current.EvaluatorSha256, historical.GetProperty("engineId").GetString()!, current.SourceFingerprint, assetCount);
        var transport = PilotTransportPreview.Validate(evidence.TransportJson, selection);
        var binding = new PilotConsentBinding(review.ProjectId, proposal.Id, proposal.AuthorizationSha256,
            evidence.HistoricalBindingSha256, historical.GetProperty("jobIoEvidenceSha256").GetString()!,
            current.LineageSha256, current.ReviewSha256, current.ProfileSha256);
        var consent = PilotConsentPreview.Prepare(binding, selection, transport, historical);
        return new CapturedAdmission(consent, transport, PilotHistoricalAttempts.ReadIds(historical), historical.Clone());
    }

    private static async Task ExcludeHistoryAsync(AppDbContext context, IReadOnlySet<string> history, CancellationToken cancellation)
    {
        var ids = history.ToArray();
        var existing = await context.NativePilotAttempts.Where(a => ids.Contains(a.AttemptId)).ToListAsync(cancellation);
        if (existing.Any(a => !a.Historical))
        {
            // A previously reserved attempt cannot become a historical qualification fixture.
            throw new DomainException(ErrorCode.PilotAdmissionAttemptReused);
        }

        var known = existing.Select(a => a.AttemptId).ToHashSet(StringComparer.Ordinal);
        context.NativePilotAttempts.AddRange(ids.Where(id => !known.Contains(id)).Select(NativePilotAttempt.ExcludeHistorical));
    }

    private static async Task RequireReservedAttemptAsync(AppDbContext context, string attemptId, CancellationToken cancellation)
    {
        if (!await context.NativePilotAttempts.AnyAsync(a => a.AttemptId == attemptId && !a.Historical, cancellation))
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }
    }

    private static async Task RequireCleanupClearAsync(AppDbContext context, CancellationToken cancellation)
    {
        // Host-wide fence. A project deletion or terminal admission cannot clear an independent obligation.
        if (await context.NativeDispatchObligations.AnyAsync(cancellation) ||
            await context.NativePilotAttempts.AnyAsync(a => a.CleanupPending, cancellation) ||
            await context.SourceSmokeReceipts.AnyAsync(r => !r.CleanupConfirmed, cancellation))
        {
            throw new DomainException(ErrorCode.PilotNativeCleanupPending);
        }
    }

    private static async Task RevokeAdmissionAsync(AppDbContext context, string proposalId, DateTimeOffset now,
        CancellationToken cancellation)
    {
        var admission = await context.NativePilotAdmissions.SingleOrDefaultAsync(a => a.ProposalId == proposalId, cancellation);
        admission?.Revoke(now);
        if (admission is not null)
        {
            var obligation = await context.NativeDispatchObligations.SingleOrDefaultAsync(o => o.AttemptId == admission.AttemptId, cancellation);
            obligation?.Interrupt(now);
        }
    }
}
