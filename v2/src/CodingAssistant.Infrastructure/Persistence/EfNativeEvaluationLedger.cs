using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Internal host control-plane ledger; not registered in production until trusted V8 evidence exists.
/// No launch, executable grant or runtime adapter is exposed by this store.</summary>
public sealed partial class EfNativeEvaluationLedger(IDbContextFactory<AppDbContext> contexts,
    INativeEvaluationEvidenceReader evidence, INativeEvaluationInspector inspector, TimeProvider clock)
{
    private IDbContextFactory<AppDbContext> AdmissionContexts => contexts;
    private TimeProvider AdmissionClock => clock;

    public async Task<NativeEvaluationReview> StageReviewAsync(ProjectId projectId, string runId, string behavioralReviewId,
        string expectedReviewSha256, string requestId, CancellationToken cancellation)
    {
        _ = HexId.Require(requestId);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var current = await ReadCurrentAsync(context, projectId, runId, behavioralReviewId, cancellation);
        if (current.ReviewSha256 != expectedReviewSha256)
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        var existing = await context.NativeEvaluationReviews.SingleOrDefaultAsync(r => r.RequestId == requestId, cancellation);
        if (existing is not null)
        {
            if (existing.IsSuccessor() || !existing.Matches(current, requestId))
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            await transaction.CommitAsync(cancellation);
            return existing;
        }

        var review = NativeEvaluationReview.Stage(current, requestId, clock.GetUtcNow());
        if (await context.NativeEvaluationReviews.AnyAsync(r => r.IdentitySha256 == review.IdentitySha256, cancellation))
        {
            throw new DomainException(ErrorCode.IdempotencyConflict);
        }

        context.NativeEvaluationReviews.Add(review);
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
        return review;
    }

    public async Task<NativeEvaluationReview> AcknowledgeAsync(ProjectId projectId, string reviewId, string? confirmation,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var review = await FindReviewAsync(context, projectId, reviewId, cancellation);
        var current = await ReadCurrentAsync(context, review, cancellation);
        review.Acknowledge(current, confirmation, clock.GetUtcNow());
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
        return review;
    }

    public async Task<NativeExecutionProposal> ProposeAsync(ProjectId projectId, string reviewId, string requestId,
        CancellationToken cancellation)
    {
        _ = HexId.Require(requestId);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var review = await FindReviewAsync(context, projectId, reviewId, cancellation);
        var current = await ReadCurrentAsync(context, review, cancellation);
        review.RequireReviewed(current);
        var existing = await context.NativeExecutionProposals.SingleOrDefaultAsync(p => p.RequestId == requestId, cancellation);
        if (existing is not null)
        {
            if (!existing.Matches(review, current, requestId))
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            await transaction.CommitAsync(cancellation);
            return existing;
        }

        if (await context.NativeExecutionProposals.AnyAsync(p => p.ReviewId == reviewId, cancellation))
        {
            throw new DomainException(ErrorCode.IdempotencyConflict);
        }

        var proposal = NativeExecutionProposal.Propose(review, current, requestId, clock.GetUtcNow());
        context.NativeExecutionProposals.Add(proposal);
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
        return proposal;
    }

    /// <summary>Capture only; release the database transaction before any future host subprocess.
    /// A later preparation/acceptance must recapture and compare the entire snapshot.</summary>
    public async Task<NativeTransportSnapshot> CaptureTransportAsync(ProjectId projectId, string proposalId,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var (proposal, review) = await FindProposalAsync(context, projectId, proposalId, cancellation);
        var snapshot = await CaptureTransportAsync(context, proposal, review, cancellation);
        await transaction.CommitAsync(cancellation);
        return snapshot;
    }

    private async Task<NativeTransportSnapshot> CaptureTransportAsync(AppDbContext context, NativeExecutionProposal proposal,
        NativeEvaluationReview review, CancellationToken cancellation)
    {
        var (source, receipt) = await ReadEvidenceAsync(context, review.ProjectId, review.RunId,
            review.Identity.BehavioralReviewId, cancellation);
        var snapshot = inspector.CaptureTransport(source, receipt, review, proposal);
        await RequireSuccessorReceiptAsync(context, review, snapshot.Identity, cancellation);
        proposal.RequireCurrent(review, snapshot.Identity);
        if (snapshot.ProposalId != proposal.Id || snapshot.AuthorizationSha256 != proposal.AuthorizationSha256)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        return snapshot;
    }

    public async Task AuthorizeClosedAsync(ProjectId projectId, string proposalId, string? confirmation,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var (proposal, review) = await FindProposalAsync(context, projectId, proposalId, cancellation);
        var current = await ReadCurrentAsync(context, review, cancellation);
        proposal.AuthorizeClosed(review, current, confirmation);
        // Even if a future change removes a domain gate, this seam may not create authority.
        throw new DomainException(ErrorCode.EvaluationExecutionAdapterNotQualified);
    }

    public async Task CancelReviewAsync(ProjectId projectId, string reviewId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var review = await FindReviewAsync(context, projectId, reviewId, cancellation);
        var proposal = await context.NativeExecutionProposals.SingleOrDefaultAsync(p => p.ReviewId == reviewId, cancellation);
        var now = clock.GetUtcNow();
        review.Cancel(now);
        proposal?.Revoke(now);
        if (proposal is not null)
        {
            await RevokeAdmissionAsync(context, proposal.Id, now, cancellation);
        }

        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public async Task RevokeProposalAsync(ProjectId projectId, string proposalId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var (proposal, _) = await FindProposalAsync(context, projectId, proposalId, cancellation);
        var now = clock.GetUtcNow();
        proposal.Revoke(now);
        await RevokeAdmissionAsync(context, proposal.Id, now, cancellation);
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public Task RecoverAsync(CancellationToken cancellation) => RecoverAsync(contexts, clock, cancellation);

    // Startup uses this recovery-only entry point without registering a review evidence provider.
    public static async Task RecoverAsync(IDbContextFactory<AppDbContext> contexts, TimeProvider clock, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        using var lease = NativeOwnerLease.AcquireFor(context);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var now = clock.GetUtcNow();
        var reviews = await context.NativeEvaluationReviews.Where(r => r.State == NativeEvaluationReviewState.Previewed)
            .ToListAsync(cancellation);
        var proposals = await context.NativeExecutionProposals.Where(p => p.State == NativeEvaluationProposalState.Proposed)
            .ToListAsync(cancellation);
        foreach (var review in reviews)
        {
            review.Interrupt(now);
        }

        foreach (var proposal in proposals)
        {
            proposal.Interrupt(now);
        }

        var admissions = await context.NativePilotAdmissions.Where(a => a.State == NativePilotAdmissionState.Prepared)
            .ToListAsync(cancellation);
        foreach (var admission in admissions)
        {
            admission.Interrupt(now);
        }

        var obligations = await context.NativeDispatchObligations
            .Where(o => o.State == NativeDispatchObligationState.PossibleLaunch).ToListAsync(cancellation);
        foreach (var obligation in obligations)
        {
            // Startup cannot infer that any process/container was absent or cleaned.
            obligation.Interrupt(now);
        }

        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    private static async Task<NativeEvaluationReview> FindReviewAsync(AppDbContext context, ProjectId projectId, string reviewId,
        CancellationToken cancellation)
    {
        _ = HexId.Require(reviewId);
        return await context.NativeEvaluationReviews.SingleOrDefaultAsync(r => r.Id == reviewId && r.ProjectId == projectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
    }

    private static async Task<(NativeExecutionProposal Proposal, NativeEvaluationReview Review)> FindProposalAsync(
        AppDbContext context, ProjectId projectId, string proposalId, CancellationToken cancellation)
    {
        _ = HexId.Require(proposalId);
        var proposal = await context.NativeExecutionProposals.SingleOrDefaultAsync(p => p.Id == proposalId &&
            context.NativeEvaluationReviews.Any(r => r.Id == p.ReviewId && r.ProjectId == projectId), cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        return (proposal, await FindReviewAsync(context, projectId, proposal.ReviewId, cancellation));
    }

    private async Task<NativeEvaluationIdentity> ReadCurrentAsync(AppDbContext context, NativeEvaluationReview review,
        CancellationToken cancellation)
    {
        var current = await ReadCurrentAsync(context, review.ProjectId, review.RunId, review.Identity.BehavioralReviewId, cancellation);
        await RequireSuccessorReceiptAsync(context, review, current, cancellation);
        return current;
    }

    private async Task<NativeEvaluationIdentity> ReadCurrentAsync(AppDbContext context, ProjectId projectId, string runId,
        string behavioralReviewId, CancellationToken cancellation)
    {
        var (source, receipt) = await ReadEvidenceAsync(context, projectId, runId, behavioralReviewId, cancellation);
        var current = inspector.Inspect(source, receipt);
        current.RequireValid();
        if (current.ProjectId != projectId.Value || current.RunId != runId || current.BehavioralReviewId != behavioralReviewId)
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        return current;
    }

    private async Task<(VerificationSource Source, NativeEvaluationEvidence Receipt)> ReadEvidenceAsync(
        AppDbContext context, ProjectId projectId, string runId, string behavioralReviewId, CancellationToken cancellation)
    {
        _ = HexId.Require(runId);
        _ = HexId.Require(behavioralReviewId);
        var source = await EfEngineeringVerificationReader.ReadAsync(context, projectId, runId, cancellation);
        var receipt = await evidence.ReadAsync(context, projectId, runId, behavioralReviewId, cancellation);
        if (receipt is null || receipt.ReviewId != behavioralReviewId || receipt.ProjectId != projectId.Value)
        {
            throw new DomainException(ErrorCode.BehavioralContractReviewRequired);
        }

        return (source, receipt);
    }

    private static async Task SaveAsync(AppDbContext context, CancellationToken cancellation)
    {
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteExtendedErrorCode: 1555 or 2067 })
        {
            throw new DomainException(ErrorCode.IdempotencyConflict);
        }
    }
}
