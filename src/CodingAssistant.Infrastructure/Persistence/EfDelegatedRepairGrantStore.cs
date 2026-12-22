using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EfDelegatedRepairGrantStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock) : IDelegatedRepairGrantStore
{
    public Task<DelegatedRepairGrantPreview> PreviewAsync(ProjectId project, string sessionId, PreviewRepairGrantRequest request,
        CancellationToken cancellation) => TransactionAsync(async db =>
        {
            var binding = await CaptureAsync(db, project, sessionId, HexId.Require(request.GrantId), request.Paths ?? [], cancellation);
            return new DelegatedRepairGrantPreview(binding, binding.Digest());
        }, cancellation);

    public Task<DelegatedRepairGrantView> ApproveAsync(ProjectId project, string sessionId, ApproveRepairGrantRequest request,
        CancellationToken cancellation) => TransactionAsync(async db =>
        {
            var id = HexId.Require(request.GrantId);
            var binding = await CaptureAsync(db, project, sessionId, id, request.Paths ?? [], cancellation);
            var grant = DelegatedRepairAuthorization.Approve(binding, request.BindingSha256, request.Confirmation, clock.GetUtcNow());
            var existing = await db.DelegatedRepairAuthorizations.SingleOrDefaultAsync(g => g.Id == id, cancellation);
            if (existing is not null)
            {
                if (existing.ProjectId != project || existing.SessionId != sessionId)
                {
                    throw new DomainException(ErrorCode.NotFound);
                }

                if (existing.Binding().Digest() != binding.Digest())
                {
                    throw new DomainException(ErrorCode.IdempotencyConflict);
                }

                return View(existing, existing.ConsumedJobId is null && existing.RevokedUtc is null);
            }

            if (await db.DelegatedRepairAuthorizations.CountAsync(g => g.ProjectId == project &&
                g.SessionId == sessionId, cancellation) >= CollaborationDecisionService.MaxDecisionsPerSession)
            {
                throw new DomainException(ErrorCode.ProjectSizeLimit);
            }

            if (await db.LineageRepairAuthorizations.AnyAsync(g => g.ProjectId == project && g.RootSessionId == sessionId &&
                g.RootSessionRevision == binding.SessionRevision, cancellation))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            if (await db.DelegatedRepairAuthorizations.AnyAsync(g => g.SessionId == sessionId &&
                g.SessionRevision == binding.SessionRevision, cancellation))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            db.DelegatedRepairAuthorizations.Add(grant);
            Record(db, grant, "DelegationApproved");
            await db.SaveChangesAsync(cancellation);
            return View(grant, true);
        }, cancellation);

    public Task<IReadOnlyList<DelegatedRepairGrantView>> ListAsync(ProjectId project, string sessionId,
        CancellationToken cancellation) => TransactionAsync<IReadOnlyList<DelegatedRepairGrantView>>(async db =>
        {
            _ = await EfCollaborationStore.FindAsync(db, project, sessionId, cancellation);
            var rows = await db.DelegatedRepairAuthorizations.Where(g => g.ProjectId == project && g.SessionId == sessionId)
                .OrderBy(g => g.SessionRevision).ToListAsync(cancellation);
            var result = new List<DelegatedRepairGrantView>();
            foreach (var grant in rows)
            {
                var canAdmit = false;
                if (grant.ConsumedJobId is null && grant.RevokedUtc is null)
                {
                    try
                    {
                        var current = await CaptureAsync(db, project, sessionId, grant.Id, grant.Binding().AllowedPaths, cancellation);
                        canAdmit = current.Digest() == grant.BindingSha256;
                    }
                    catch (DomainException)
                    {
                        // Stale history remains readable, not actionable.
                    }
                }

                result.Add(View(grant, canAdmit));
            }

            return result;
        }, cancellation);

    public Task<DelegatedRepairGrantView> RevokeAsync(ProjectId project, string sessionId, string grantId,
        ChangeCollaborationRequest request, CancellationToken cancellation) => TransactionAsync(async db =>
        {
            var grant = await FindAsync(db, project, sessionId, grantId, cancellation);
            var revision = grant.Revision;
            // Revocation must remain possible when the parent, policy or session is no longer current.
            grant.Revoke(request.ExpectedRevision, request.BindingSha256, request.Confirmation, clock.GetUtcNow());
            if (revision != grant.Revision)
            {
                Record(db, grant, "DelegationRevoked");
                await db.SaveChangesAsync(cancellation);
            }

            return View(grant, false);
        }, cancellation);

    internal static async Task<DelegatedRepairAuthorization> FindAsync(AppDbContext db, ProjectId project, string sessionId,
        string grantId, CancellationToken cancellation) =>
        await db.DelegatedRepairAuthorizations.SingleOrDefaultAsync(g => g.Id == grantId &&
            g.ProjectId == project && g.SessionId == sessionId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);

    private static async Task<DelegatedRepairGrantBinding> CaptureAsync(AppDbContext db, ProjectId project, string sessionId,
        string grantId, IReadOnlyList<string> paths, CancellationToken cancellation)
    {
        if (await db.LineageCoordinationEpochs.AnyAsync(e => e.ProjectId == project && e.ChildSessionId == sessionId, cancellation))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var session = await EfCollaborationStore.FindAsync(db, project, sessionId, cancellation);
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, session.RunId, cancellation);
        var delegation = await EfDelegationStore.LoadAsync(db, project, cancellation);
        var current = CollaborationBinding.Capture(source.State, source.LineageSha256, source.LatestSource, delegation);
        return DelegatedRepairGrantBinding.Preview(grantId, session, current, delegation, source.State, paths);
    }

    private static DelegatedRepairGrantView View(DelegatedRepairAuthorization grant, bool canAdmit) =>
        new(grant.Binding(), grant.BindingSha256, grant.Revision, grant.ConsumedJobId, grant.AdmissionSha256,
            grant.ApprovedUtc, grant.ConsumedUtc, grant.RevokedUtc, canAdmit);

    private void Record(AppDbContext db, DelegatedRepairAuthorization grant, string kind) =>
        ActivityLog.Append(db, ActivityEvent.Create(grant.ProjectId, kind, clock.GetUtcNow(),
            new ActivityDetails(ActivityActor.HumanOwner, ReferenceType: "DelegatedRepairGrant",
                ReferenceId: grant.Id, ReferenceSequence: grant.Revision, SourceSha256: grant.Binding().Source.SourceSha256)));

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
