using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Fresh exact-child reviews reuse the existing review jobs, leases and reports. No synthetic decision
/// receipt, schema change, repair admission or runtime authority is introduced.</summary>
internal sealed class EfLineageChildReviewStore(IDbContextFactory<AppDbContext> contexts) : ILineageChildReviewStore
{
    public async Task<DelegatedReviewAdmission?> AdmitNextAsync(ProjectId project, JobId predecessor, AgentRole role,
        string model, string modelDigest, DateTimeOffset now, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var prior = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == predecessor, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        if (prior.State != JobState.Succeeded || prior.Attempt != 1 || prior.MaxAttempts != 1)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        LineageCoordinationEpoch? epoch;
        if (role == AgentRole.LeadSoftwareEngineer)
        {
            var candidates = await db.LineageCoordinationEpochs.Where(e => e.ProjectId == project &&
                e.ReceiptJson.Contains(predecessor.Value)).Take(9).ToListAsync(cancellation);
            epoch = candidates.SingleOrDefault(e => e.Receipt().RecheckJobId == predecessor.Value);
            if (epoch is null)
            {
                return null;
            }
        }
        else if (role == AgentRole.QaEngineer && prior.Kind == SourceReviewRoles.JobKind(AgentRole.LeadSoftwareEngineer))
        {
            var priorOrigin = DelegatedReviewEvidence.ReadReviewBinding(prior, AgentRole.LeadSoftwareEngineer).LineageOrigin;
            if (priorOrigin is null)
            {
                return null;
            }

            epoch = await FindEpochAsync(db, project, priorOrigin, cancellation);
        }
        else
        {
            throw new DomainException(ErrorCode.InvalidAgentRole);
        }

        var (authority, handoff, session) = await CurrentAsync(db, epoch, cancellation);
        var origin = LineageChildReviewOrigin.Capture(authority, handoff, session, role, predecessor.Value,
            prior.BindingSha256 ?? throw new DomainException(ErrorCode.SourceChanged));
        await RequirePredecessorAsync(db, origin, cancellation);
        var previous = (await HistoryAsync(db, project, handoff.ChildSessionId, cancellation))
            .SingleOrDefault(e => e.Origin.Reviewer == role);
        if (previous is not null)
        {
            if (previous.Origin != origin)
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            await transaction.CommitAsync(cancellation);
            return new(previous.Job.Id, false);
        }

        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, handoff.Child.RunId, cancellation);
        var binding = EfLeadReviewStore.Binding(source, model, modelDigest) with { LineageOrigin = origin };
        var review = await EfLeadReviewStore.AddReviewAsync(db, project, binding, role, now, cancellation);
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return new(review.Id, true);
    }

    internal static async Task RequireAsync(AppDbContext db, LineageChildReviewOrigin origin, CancellationToken cancellation)
    {
        var epoch = await FindEpochAsync(db, origin.Source.ProjectId, origin, cancellation);
        var (authority, handoff, session) = await CurrentAsync(db, epoch, cancellation);
        var actual = LineageChildReviewOrigin.Capture(authority, handoff, session, origin.Reviewer,
            origin.PredecessorJobId, origin.PredecessorBindingSha256);
        if (actual != origin)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        await RequirePredecessorAsync(db, origin, cancellation);
    }

    // Historical review provenance is not live authority. Reconstruct the exact epoch and its successful
    // predecessor without requiring that the reviewed parent remain latest or the epoch remain active.
    // The outer lineage reader independently validates the complete preceding repair/recheck chain.
    internal static async Task RequireHistoricalAsync(AppDbContext db, LineageChildReviewOrigin origin,
        CancellationToken cancellation)
    {
        var epoch = await FindEpochAsync(db, origin.Source.ProjectId, origin, cancellation);
        var authority = await EfLineageRepairStore.FindAsync(db, epoch.ProjectId, epoch.AuthorizationId, cancellation);
        var admissions = authority.Admissions();
        var handoff = epoch.Receipt();
        var session = await EfCollaborationStore.FindAsync(db, epoch.ProjectId, epoch.ChildSessionId, cancellation);
        session.RequireCurrent(handoff.Child);
        if (origin.Admission < 1 || origin.Admission > admissions.Count ||
            origin.AuthorizationSha256 != authority.ApprovalSha256 || origin.HandoffSha256 != handoff.Digest() ||
            handoff.AuthorizationSha256 != authority.ApprovalSha256 || handoff.Child != origin.Source ||
            handoff.ChildSessionId != session.Id || origin.SessionRevision != 1 || session.CreatedUtc != epoch.CreatedUtc ||
            handoff.RepairJobId != admissions[origin.Admission - 1].JobId ||
            handoff.RepairBindingSha256 != admissions[origin.Admission - 1].BindingSha256 ||
            handoff.Child.RunId != admissions[origin.Admission - 1].ChildRunId ||
            (origin.Reviewer == AgentRole.LeadSoftwareEngineer &&
                (origin.PredecessorJobId != handoff.RecheckJobId || origin.PredecessorBindingSha256 != handoff.RecheckBindingSha256)))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var recheckId = JobId.Parse(handoff.RecheckJobId);
        var recheck = await db.RepairRechecks.SingleOrDefaultAsync(e => e.ProjectId == epoch.ProjectId &&
            e.Id == recheckId, cancellation);
        if (recheck is null || recheck.CycleId.Value != handoff.RepairJobId ||
            recheck.BindingSha256 != handoff.RecheckBindingSha256 || recheck.VerdictsSha256 != handoff.RecheckVerdictsSha256 ||
            recheck.VerdictsJson is null || Sha256Hex.Of(recheck.VerdictsJson).Value != handoff.RecheckVerdictsSha256 ||
            !await db.Jobs.AnyAsync(j => j.ProjectId == epoch.ProjectId && j.Id == recheckId &&
                j.State == JobState.Succeeded && j.BindingSha256 == handoff.RecheckBindingSha256, cancellation))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        await RequirePredecessorAsync(db, origin, cancellation, historical: true);
    }

    private static async Task RequirePredecessorAsync(AppDbContext db, LineageChildReviewOrigin origin,
        CancellationToken cancellation, bool historical = false)
    {
        var priorId = JobId.Parse(origin.PredecessorJobId);
        var prior = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == origin.Source.ProjectId && j.Id == priorId,
            cancellation) ?? throw new DomainException(ErrorCode.SourceChanged);
        if (prior.State != JobState.Succeeded || prior.Attempt != 1 || prior.MaxAttempts != 1 ||
            prior.BindingSha256 != origin.PredecessorBindingSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (origin.Reviewer == AgentRole.LeadSoftwareEngineer)
        {
            if (prior.Kind != "engineering.recheck")
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return;
        }

        var leadRole = AgentRole.LeadSoftwareEngineer;
        var binding = DelegatedReviewEvidence.ReadReviewBinding(prior, leadRole);
        if (prior.Kind != SourceReviewRoles.JobKind(leadRole) || binding.LineageOrigin is not { } lead ||
            lead.Source != origin.Source || lead.AuthorizationId != origin.AuthorizationId ||
            lead.AuthorizationSha256 != origin.AuthorizationSha256 || lead.HandoffSha256 != origin.HandoffSha256 ||
            lead.SessionId != origin.SessionId || lead.SessionRevision != origin.SessionRevision ||
            lead.Admission != origin.Admission || lead.Reviewer != leadRole)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var review = await EfLeadReviewStore.FindAsync(db, origin.Source.ProjectId, prior.Id, leadRole, cancellation);
        var source = historical ? await EfEngineeringVerificationReader.ReadAsync(db, origin.Source.ProjectId,
            origin.Source.RunId, cancellation) : null;
        if (review.State != LeadReviewState.Reviewed ||
            !await EfLeadReviewStore.CurrentAsync(db, review, leadRole, review.Reports(), cancellation, source, pinnedParent: historical))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    private static async Task<LineageCoordinationEpoch> FindEpochAsync(AppDbContext db, ProjectId project,
        LineageChildReviewOrigin origin, CancellationToken cancellation) =>
        await db.LineageCoordinationEpochs.SingleOrDefaultAsync(e => e.ProjectId == project &&
            e.AuthorizationId == origin.AuthorizationId && e.Admission == origin.Admission &&
            e.ChildSessionId == origin.SessionId, cancellation) ?? throw new DomainException(ErrorCode.SourceChanged);

    private static async Task<(LineageRepairAuthorization Authority, LineageCoordinationHandoff Handoff,
        CollaborationSession Session)> CurrentAsync(AppDbContext db, LineageCoordinationEpoch epoch,
        CancellationToken cancellation)
    {
        var authority = await EfLineageRepairStore.FindAsync(db, epoch.ProjectId, epoch.AuthorizationId, cancellation);
        authority.RequireActive();
        var convergence = await LineageRepairEvidence.ReadAsync(db, authority, cancellation);
        var handoff = await LineageCoordinationEpochStore.ReadCurrentAsync(db, authority, convergence, cancellation)
            ?? throw new DomainException(ErrorCode.SourceChanged);
        if (handoff != epoch.Receipt())
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var session = await EfCollaborationStore.FindAsync(db, epoch.ProjectId, epoch.ChildSessionId, cancellation);
        return (authority, handoff, session);
    }

    internal sealed record Entry(Job Job, LineageChildReviewOrigin Origin);

    internal static async Task<IReadOnlyList<Entry>> HistoryAsync(AppDbContext db, ProjectId project, string sessionId,
        CancellationToken cancellation)
    {
        var rows = await db.Jobs.Where(j => j.ProjectId == project &&
            (j.Kind == "review.lead" || j.Kind == "review.qa") && j.PayloadJson.Contains(sessionId))
            .OrderBy(j => j.CreatedUtc).ThenBy(j => j.Id).ToListAsync(cancellation);
        var result = new List<Entry>();
        foreach (var job in rows)
        {
            var binding = DelegatedReviewEvidence.ReadReviewBinding(job, SourceReviewRoles.FromJobKind(job.Kind));
            if (binding.LineageOrigin is { } origin && origin.SessionId == sessionId)
            {
                result.Add(new(job, origin));
            }
        }

        if (result.Count > 2 || result.Select(e => e.Origin.Reviewer).Distinct().Count() != result.Count)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return result;
    }

    internal static async Task<IReadOnlyList<LineageChildReviewView>> ViewsAsync(AppDbContext db, ProjectId project,
        string sessionId, CancellationToken cancellation)
    {
        var views = new List<LineageChildReviewView>();
        foreach (var entry in await HistoryAsync(db, project, sessionId, cancellation))
        {
            var review = await EfLeadReviewStore.FindAsync(db, project, entry.Job.Id, entry.Origin.Reviewer, cancellation);
            if (review.BindingSha256 != entry.Job.BindingSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            views.Add(new(review.Id.Value, entry.Origin.Reviewer.ToString(), entry.Job.State.ToString(),
                review.State.ToString(), review.BindingSha256, review.ReportsSha256, review.ErrorCode ?? entry.Job.ErrorCode));
        }

        return views;
    }
}
