using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EfLineageRepairStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock) : ILineageRepairStore
{
    public Task<LineageRepairPreview> PreviewAsync(ProjectId project, string sessionId, LineageRepairRequest request,
        CancellationToken cancellation) => TransactionAsync(async db =>
        {
            var approval = await CaptureAsync(db, project, sessionId, request, cancellation);
            return new LineageRepairPreview(approval, approval.Digest());
        }, cancellation);

    public Task<LineageRepairView> ApproveAsync(ProjectId project, string sessionId, LineageRepairRequest request,
        CancellationToken cancellation) => TransactionAsync(async db =>
        {
            var approval = await CaptureAsync(db, project, sessionId, request, cancellation);
            var row = LineageRepairAuthorization.Approve(approval, request.ApprovalSha256, request.Confirmation, clock.GetUtcNow());
            var existing = await db.LineageRepairAuthorizations.SingleOrDefaultAsync(a => a.Id == row.Id, cancellation);
            if (existing is not null)
            {
                if (existing.ProjectId != project || existing.RootSessionId != sessionId)
                {
                    throw new DomainException(ErrorCode.NotFound);
                }

                if (existing.Approval().Digest() != approval.Digest())
                {
                    throw new DomainException(ErrorCode.IdempotencyConflict);
                }

                return await ViewAsync(db, existing, cancellation);
            }

            if (await db.LineageRepairAuthorizations.AnyAsync(a => a.ProjectId == project &&
                a.RootSessionId == sessionId && a.RootSessionRevision == row.RootSessionRevision, cancellation) ||
                await db.DelegatedRepairAuthorizations.AnyAsync(a => a.ProjectId == project &&
                    a.SessionId == sessionId && a.SessionRevision == row.RootSessionRevision, cancellation))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            if (await db.LineageRepairAuthorizations.CountAsync(a => a.ProjectId == project, cancellation) >= 200)
            {
                throw new DomainException(ErrorCode.ProjectSizeLimit);
            }

            db.LineageRepairAuthorizations.Add(row);
            Record(db, row, "DelegationApproved");
            await db.SaveChangesAsync(cancellation);
            return await ViewAsync(db, row, cancellation);
        }, cancellation);

    public Task<LineageRepairView> GetAsync(ProjectId project, string id, CancellationToken cancellation) =>
        TransactionAsync(async db => await ViewAsync(db, await FindAsync(db, project, id, cancellation), cancellation), cancellation);

    public Task<LineageRepairView> RevokeAsync(ProjectId project, string id, ChangeCollaborationRequest request,
        CancellationToken cancellation) => TransactionAsync(async db =>
        {
            var row = await FindAsync(db, project, id, cancellation);
            var revision = row.Revision;
            row.Revoke(request.ExpectedRevision, request.BindingSha256, request.Confirmation, clock.GetUtcNow());
            if (revision != row.Revision)
            {
                Record(db, row, "DelegationRevoked");
                await LineageCoordinationEpochStore.InterruptChildAsync(db, project, row.Id, null, clock.GetUtcNow(), cancellation);
                await db.SaveChangesAsync(cancellation);
            }

            return await ViewAsync(db, row, cancellation);
        }, cancellation);

    public async Task<IReadOnlyList<string>> ForSessionAsync(ProjectId project, string sessionId, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        _ = await EfCollaborationStore.FindAsync(db, project, sessionId, cancellation);
        return await db.LineageRepairAuthorizations.Where(a => a.ProjectId == project && a.RootSessionId == sessionId)
            .Select(a => a.Id).Union(db.LineageCoordinationEpochs.Where(e => e.ProjectId == project && e.ChildSessionId == sessionId)
                .Select(e => e.AuthorizationId)).ToListAsync(cancellation);
    }

    public Task<bool> HandoffAfterRecheckAsync(ProjectId project, JobId recheckId, string? bindingSha256,
        CancellationToken cancellation) => TransactionAsync(db => LineageCoordinationEpochStore.HandoffAfterRecheckAsync(
            db, project, recheckId, bindingSha256, clock.GetUtcNow(), cancellation), cancellation);

    internal static async Task<LineageRepairAuthorization> FindAsync(AppDbContext db, ProjectId project, string id,
        CancellationToken cancellation) =>
        await db.LineageRepairAuthorizations.SingleOrDefaultAsync(a => a.ProjectId == project && a.Id == id, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);

    private static async Task<LineageRepairApproval> CaptureAsync(AppDbContext db, ProjectId project, string sessionId,
        LineageRepairRequest request, CancellationToken cancellation)
    {
        if (await db.LineageCoordinationEpochs.AnyAsync(e => e.ProjectId == project && e.ChildSessionId == sessionId, cancellation))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var session = await EfCollaborationStore.FindAsync(db, project, sessionId, cancellation);
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, session.RunId, cancellation);
        var delegation = await EfDelegationStore.LoadAsync(db, project, cancellation);
        var current = CollaborationBinding.Capture(source.State, source.LineageSha256, source.LatestSource, delegation);
        var scope = LineageRepairScope.Preview(HexId.Require(request.AuthorizationId), session, current, delegation, source.State,
            request.Paths ?? [], request.MaxAdmissions, request.AllowInScopeAdditionalConcerns);
        var proposal = await EfRepairProposalStore.FindAsync(db, project, HexId.Require(request.ProposalId), cancellation);
        await EfRepairProposalStore.RequireCurrentProposalAsync(db, proposal, cancellation);
        if (proposal.RunId != current.RunId || proposal.SnapshotSha256 != request.ProposalSha256 ||
            proposal.TriageSha256 != request.TriageSha256 || proposal.Revision != request.TriageRevision ||
            proposal.Decisions().Count != proposal.Snapshot().Findings.Count)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var concerns = EfRepairRecoveryStore.ClassifiedBlocking(proposal).OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new LineageConcern(pair.Key, pair.Value.Path)).ToArray();
        var plan = AdaptiveRemediationPlan.Build(session, current, source.State, proposal);
        if (scope.Root.AllowedPaths.Any(path => !plan.RepairCandidatePaths.Contains(path, StringComparer.Ordinal)) ||
            concerns.Length == 0)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var approval = new LineageRepairApproval(scope, proposal.Id, proposal.SnapshotSha256, proposal.TriageSha256,
            proposal.Revision, concerns);
        _ = LineageRepairAuthorization.Approve(approval, approval.Digest(), "AUTHORIZE LINEAGE REPAIR " + approval.Digest(),
            DateTimeOffset.UnixEpoch);
        return approval;
    }

    private static async Task<LineageRepairView> ViewAsync(AppDbContext db, LineageRepairAuthorization row,
        CancellationToken cancellation)
    {
        var approval = row.Approval();
        var admissions = row.Admissions();
        LineageConvergenceDecision? decision = null;
        LineageCoordinationHandoff? handoff = null;
        IReadOnlyList<LineageChildReviewView>? childReviews = null;
        LineageChildInvestigationView? investigation = null;
        LineageContinuationView? continuation = null;
        string? refusal = null;
        var current = false;
        try
        {
            decision = await LineageRepairEvidence.ReadAsync(db, row, cancellation);
            if (row.RevokedUtc is null)
            {
                handoff = await LineageCoordinationEpochStore.ReadCurrentAsync(db, row, decision, cancellation);
                if (handoff is null)
                {
                    await LineageRepairEvidence.RequireRootAsync(db, row, cancellation);
                }

                if (handoff is not null)
                {
                    childReviews = await EfLineageChildReviewStore.ViewsAsync(db, row.ProjectId, handoff.ChildSessionId, cancellation);
                    investigation = await EfLineageChildInvestigationStore.ViewAsync(db, row, handoff, childReviews, cancellation);
                    var session = await EfCollaborationStore.FindAsync(db, row.ProjectId, handoff.ChildSessionId, cancellation);
                    continuation = await EfLineageContinuationStore.ViewAsync(db, session, investigation, cancellation);
                }

                current = true;
            }
        }
        catch (DomainException error)
        {
            refusal = error.Error.Code;
        }

        return new(approval, row.ApprovalSha256, row.Revision, row.ApprovedUtc, row.RevokedUtc,
            admissions, decision, current, refusal, handoff, childReviews, investigation, continuation);
    }

    private void Record(AppDbContext db, LineageRepairAuthorization row, string kind) =>
        ActivityLog.Append(db, ActivityEvent.Create(row.ProjectId, kind, clock.GetUtcNow(),
            new ActivityDetails(ActivityActor.HumanOwner, ReferenceType: "LineageRepairAuthorization",
                ReferenceId: row.Id, ReferenceSequence: row.Revision, SourceSha256: row.Approval().Scope.Root.Source.SourceSha256)));

    private async Task<T> TransactionAsync<T>(Func<AppDbContext, Task<T>> action, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        try
        {
            var result = await action(db);
            await transaction.CommitAsync(cancellation);
            return result;
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new DomainException(ErrorCode.IdempotencyConflict);
        }
    }
}
