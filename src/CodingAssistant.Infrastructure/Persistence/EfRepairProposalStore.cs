using CodingAssistant.Application.CoordinationWorkflows;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Read-through findings and durable owner triage; all current-authority checks share one transaction.</summary>
internal sealed partial class EfRepairProposalStore(IDbContextFactory<AppDbContext> contexts) : IRepairProposalStore, CodingAssistant.Application.CoordinationWorkflows.ICoordinationRepairPreparationStore
{
    private const int HistoryLimit = 200;

    public Task<EngineeringIssuePage> IssuesAsync(ProjectId project, string? runId, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            _ = await EfProjectStore.FindAsync(context, project, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            runId ??= await context.EngineeringRuns.Where(r => r.ProjectId == project)
                .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellation);
            if (runId is null)
            {
                return new EngineeringIssuePage(project.Value, null, null, null, false, []);
            }

            return await IssuesForRunAsync(context, project, runId, cancellation);
        }, cancellation);

    internal static async Task<EngineeringIssuePage> IssuesForRunAsync(AppDbContext context, ProjectId project,
        string runId, CancellationToken cancellation)
    {
        var source = await EfEngineeringVerificationReader.ReadAsync(context, project, runId, cancellation);
        var fingerprint = source.State.SourceFingerprint();
        var currentSource = IsCurrentSource(source);
        var occurrences = new List<FindingOccurrence>();
        foreach (var role in new[] { AgentRole.LeadSoftwareEngineer, AgentRole.QaEngineer })
        {
            var roleReviews = EfLeadReviewStore.ForRole(context, project, role);
            var latest = await roleReviews.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id)
                .Select(r => r.Id).FirstOrDefaultAsync(cancellation);
            var reviews = await roleReviews.Where(r => r.RunId == runId && r.State == LeadReviewState.Reviewed &&
                r.SourceSha256 == fingerprint && r.PlanSha256 == source.State.Run.PlanSha256)
                .OrderBy(r => r.CreatedUtc).ThenBy(r => r.Id).Take(HistoryLimit + 1).ToListAsync(cancellation);
            RequireBounded(reviews.Count);
            foreach (var review in reviews)
            {
                occurrences.AddRange(await OccurrencesAsync(context, review, role, review.Id == latest, source, cancellation));
            }
        }

        var proposals = await context.RepairProposals.Where(p => p.ProjectId == project && p.RunId == runId)
            .OrderBy(p => p.CreatedUtc).ThenBy(p => p.Id).Take(HistoryLimit + 1).ToListAsync(cancellation);
        RequireBounded(proposals.Count);
        var triage = new List<EngineeringIssueTriage>();
        foreach (var proposal in proposals)
        {
            var view = await ViewAsync(context, proposal, cancellation);
            triage.AddRange(view.Decisions.Select(d =>
                new EngineeringIssueTriage(proposal.Id, proposal.ReviewId.Value, view.Current, d)));
        }

        var dispositions = await context.IssueDispositions.AsNoTracking().Where(d => d.ProjectId == project)
            .OrderBy(d => d.Revision).ToListAsync(cancellation);
        var issues = EngineeringIssueProjection.Group(project, runId, fingerprint, source.State.Run.PlanSha256, occurrences);
        return new EngineeringIssuePage(project.Value, runId, fingerprint, source.State.Run.PlanSha256, currentSource,
            issues.Select(issue => new EngineeringIssueEntry(
                issue with { Dispositions = dispositions.Where(d => d.IssueId == issue.Id).Select(d => d.ToRecord()).ToArray() },
                triage.Where(t => t.Decision.IssueId == issue.Id).ToArray())).ToArray());
    }

    public Task<RepairProposalView> ProposeAsync(ProjectId project, CreateRepairProposalRequest request,
        DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            if ((request.LeadReviewId is null) == (request.QaReviewId is null))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            await RequireNoActiveSourceCoordinationAsync(context, project, cancellation);

            var role = request.QaReviewId is not null ? AgentRole.QaEngineer : AgentRole.LeadSoftwareEngineer;
            var id = JobId.Parse(request.QaReviewId ?? request.LeadReviewId);
            var review = await EfLeadReviewStore.FindAsync(context, project, id, role, cancellation);
            var source = await EfEngineeringVerificationReader.ReadAsync(context, project, review.RunId, cancellation);
            var occurrences = await RequireCurrentReviewAsync(context, review, role, source, cancellation);
            var proposal = RepairProposal.Create(project, review, role, source.State, occurrences, now);
            var prior = await context.RepairProposals.SingleOrDefaultAsync(p => p.ProjectId == project && p.ReviewId == id, cancellation);
            if (prior is not null)
            {
                if (prior.SnapshotSha256 != proposal.SnapshotSha256)
                {
                    throw new DomainException(ErrorCode.IdempotencyConflict);
                }

                return await ViewAsync(context, prior, cancellation);
            }

            context.RepairProposals.Add(proposal);
            ActivityLog.Append(context, ActivityEvent.Create(project, "RepairRequested", now,
                new ActivityDetails(ActivityActor.HumanOwner, ReferenceType: "RepairProposal", ReferenceId: proposal.Id,
                    SourceSha256: review.SourceSha256)));
            await context.SaveChangesAsync(cancellation);
            return View(proposal, true);
        }, cancellation);

    public Task<RepairProposalView?> LatestAsync(ProjectId project, CancellationToken cancellation) =>
        TransactionAsync<RepairProposalView?>(async context =>
        {
            _ = await EfProjectStore.FindAsync(context, project, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            var proposal = await context.RepairProposals.Where(p => p.ProjectId == project)
                .OrderByDescending(p => p.CreatedUtc).ThenByDescending(p => p.Id).FirstOrDefaultAsync(cancellation);
            return proposal is null ? null : await ViewAsync(context, proposal, cancellation);
        }, cancellation);

    public Task<RepairProposalView> GetAsync(ProjectId project, string proposalId, CancellationToken cancellation) =>
        TransactionAsync(async context => await ViewAsync(context, await FindAsync(context, project, proposalId, cancellation),
            cancellation), cancellation);

    public Task<RepairProposalView> ClassifyAsync(ProjectId project, string proposalId, ClassifyRepairFindingRequest request,
        DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            await RequireNoActiveSourceCoordinationAsync(context, project, cancellation);
            var proposal = await FindAsync(context, project, proposalId, cancellation);
            await RequireCurrentProposalAsync(context, proposal, cancellation);
            var previousRevision = proposal.Revision;
            _ = proposal.Classify(request.ProposalSha256, request.ExpectedRevision, request.Path, request.Index,
                request.Classification, request.Rationale, now);
            if (proposal.Revision != previousRevision)
            {
                var snapshot = proposal.Snapshot();
                ActivityLog.Append(context, ActivityEvent.Create(project, "RepairFindingClassified", now,
                    new ActivityDetails(ActivityActor.HumanOwner, ReferenceType: "RepairProposal", ReferenceId: proposal.Id,
                        SourceSha256: snapshot.SourceSha256)));
                await context.SaveChangesAsync(cancellation);
            }

            return View(proposal, true);
        }, cancellation);

    internal static async Task RequireNoActiveSourceCoordinationAsync(AppDbContext context, ProjectId project,
        CancellationToken cancellation)
    {
        if (await context.CoordinationGrants.AnyAsync(g => g.ProjectId == project &&
            g.Phase == CoordinationPhase.SourceAndReview && g.State == CoordinationGrantState.Approved, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }
    }

    private static bool IsCurrentSource(VerificationSource source)
    {
        try
        {
            source.State.RequireBinding();
            return source.LatestSource && source.State.HasReviewableSource && Sha256Hex.IsValid(source.LineageSha256);
        }
        catch (DomainException)
        {
            return false;
        }
    }

    private static async Task<IReadOnlyList<FindingOccurrence>> OccurrencesAsync(AppDbContext context, LeadReviewRun review,
        AgentRole role, bool latest, VerificationSource source, CancellationToken cancellation)
    {
        if (role == AgentRole.LeadSoftwareEngineer)
        {
            var reports = review.Reports();
            var current = await EfLeadReviewStore.CurrentAsync(context, review, role, reports, cancellation, source);
            return EngineeringIssueProjection.Lead(review.Id.Value, reports, current, latest);
        }

        var qaReports = review.QaReports();
        var qaCurrent = await EfLeadReviewStore.CurrentAsync(context, review, role, qaReports, cancellation, source);
        return EngineeringIssueProjection.Qa(review.Id.Value, qaReports, qaCurrent, latest);
    }

    private static async Task<IReadOnlyList<FindingOccurrence>> RequireCurrentReviewAsync(AppDbContext context,
        LeadReviewRun review, AgentRole role, VerificationSource source, CancellationToken cancellation,
        bool allowEmpty = false)
    {
        var latest = await EfLeadReviewStore.ForRole(context, review.ProjectId, role)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellation);
        if (latest != review.Id || review.State != LeadReviewState.Reviewed)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (!IsCurrentSource(source))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        // Require exact accepted per-file receipts even for a review with no findings.
        if (role == AgentRole.LeadSoftwareEngineer)
        {
            if (!await EfLeadReviewStore.CurrentAsync(context, review, role, review.Reports(), cancellation, source))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }
        else if (!await EfLeadReviewStore.CurrentAsync(context, review, role, review.QaReports(), cancellation, source))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var occurrences = await OccurrencesAsync(context, review, role, true, source, cancellation);
        if (!allowEmpty && occurrences.Count == 0)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        return occurrences;
    }

    internal static async Task RequireCurrentProposalAsync(AppDbContext context, RepairProposal proposal, CancellationToken cancellation)
    {
        await EfDelegatedTriageStore.RequireReceiptsAsync(context, proposal, cancellation);
        var snapshot = proposal.Snapshot();
        var role = snapshot.Origin switch
        {
            "LeadSoftwareEngineer" => AgentRole.LeadSoftwareEngineer,
            "QaEngineer" => AgentRole.QaEngineer,
            _ => throw new DomainException(ErrorCode.InvalidState),
        };
        var review = await EfLeadReviewStore.FindAsync(context, proposal.ProjectId, proposal.ReviewId, role, cancellation);
        var source = await EfEngineeringVerificationReader.ReadAsync(context, proposal.ProjectId, review.RunId, cancellation);
        var occurrences = await RequireCurrentReviewAsync(context, review, role, source, cancellation);
        var rebuilt = RepairProposal.Create(proposal.ProjectId, review, role, source.State, occurrences, proposal.CreatedUtc);
        if (rebuilt.SnapshotSha256 != proposal.SnapshotSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    private static async Task<RepairProposalView> ViewAsync(AppDbContext context, RepairProposal proposal, CancellationToken cancellation)
    {
        var current = true;
        try
        {
            await RequireCurrentProposalAsync(context, proposal, cancellation);
        }
        catch (DomainException)
        {
            current = false;
        }

        return View(proposal, current);
    }

    private static RepairProposalView View(RepairProposal proposal, bool current) =>
        new(proposal.Id, proposal.Snapshot(), proposal.SnapshotSha256, proposal.TriageSha256, proposal.Revision,
            proposal.CreatedUtc, current, proposal.Decisions(), current ? proposal.CandidatePaths() : []);

    private static void RequireBounded(int count)
    {
        if (count > HistoryLimit)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }
    }

    internal static async Task<RepairProposal> FindAsync(AppDbContext context, ProjectId project, string proposalId,
        CancellationToken cancellation) =>
        await context.RepairProposals.SingleOrDefaultAsync(p => p.ProjectId == project && p.Id == proposalId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);

    private async Task<T> TransactionAsync<T>(Func<AppDbContext, Task<T>> action, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        try
        {
            var value = await action(context);
            await transaction.CommitAsync(cancellation);
            return value;
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
    }
}
