using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner-private policy, session and immutable repair authorization references in one transaction.</summary>
internal sealed class EfTeamAuthorizationEvidenceReader(IDbContextFactory<AppDbContext> contexts) : ITeamAuthorizationEvidenceReader
{
    public async Task<TeamAuthorizationEvidence> ReadAsync(ProjectId project, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        _ = await EfProjectStore.FindAsync(db, project, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        var delegation = await EfDelegationStore.LoadAsync(db, project, cancellation);
        var latest = delegation.Latest;
        var policy = latest is null ? null : new TeamPolicyEvidence(latest.Revision, latest.PolicySha256, latest.PlanSha256,
            latest.HasValidBinding() ? delegation.EffectiveStatus(latest) : "INVALID_BINDING",
            latest.Operations.Select(o => o.ToString()).ToArray(),
            latest.HasValidBinding() && delegation.IsCurrent(latest), latest.ApprovedUtc);
        var session = await db.CollaborationSessions.Where(s => s.ProjectId == project)
            .OrderByDescending(s => s.State == CollaborationSessionState.AwaitingDecision)
            .ThenByDescending(s => s.CreatedUtc).ThenByDescending(s => s.Id).FirstOrDefaultAsync(cancellation);
        var view = session is null ? null : await EfCollaborationStore.ReadViewAsync(db, session, cancellation);
        var single = await db.DelegatedRepairAuthorizations.Where(g => g.ProjectId == project)
            .Take(201).ToListAsync(cancellation);
        var lineage = await db.LineageRepairAuthorizations.Where(g => g.ProjectId == project)
            .Take(201).ToListAsync(cancellation);
        if (single.Count + lineage.Count > 200)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        var references = new List<TeamRepairAuthorizationReference>();
        foreach (var row in single)
        {
            var binding = row.Binding();
            if (binding.Digest() != row.BindingSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            references.Add(new(row.Id, "SingleUse", row.SessionId, row.BindingSha256, row.Revision, 1,
                row.ConsumedJobId is null ? 0 : 1, binding.AllowedPaths, false, row.ApprovedUtc, row.RevokedUtc));
        }

        foreach (var row in lineage)
        {
            var approval = row.Approval();
            if (approval.Digest() != row.ApprovalSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            references.Add(new(row.Id, "Lineage", row.RootSessionId, row.ApprovalSha256, row.Revision,
                approval.Scope.MaxAdmissions, row.Admissions().Count, approval.Scope.Root.AllowedPaths,
                approval.Scope.AllowInScopeAdditionalConcerns, row.ApprovedUtc, row.RevokedUtc));
        }

        var result = new TeamAuthorizationEvidence(project.Value, delegation.CurrentPlan?.PlanSha256, policy, view,
            references.OrderBy(r => r.ApprovedUtc).ThenBy(r => r.Id, StringComparer.Ordinal).ToArray());
        await transaction.CommitAsync(cancellation);
        return result;
    }
}
