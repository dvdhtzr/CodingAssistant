using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Reconstructs both fresh role reports, creates advisory proposals and selects one next unclassified
/// occurrence. Each inference and classification uses the existing durable delegated triage job.</summary>
internal sealed class EfLineageChildInvestigationStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock)
    : ILineageChildInvestigationStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public async Task<LineageChildInvestigationRequest?> PrepareNextAsync(ProjectId project, JobId predecessor,
        CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == predecessor, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        if (job.State != JobState.Succeeded || job.Attempt != 1 || job.MaxAttempts != 1)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        string sessionId;
        DelegatedTriageJob? triage = null;
        if (job.Kind == SourceReviewRoles.JobKind(AgentRole.QaEngineer))
        {
            var origin = DelegatedReviewEvidence.ReadReviewBinding(job, AgentRole.QaEngineer).LineageOrigin;
            if (origin is null)
            {
                return null;
            }

            await EfLineageChildReviewStore.RequireAsync(db, origin, cancellation);
            sessionId = origin.SessionId;
        }
        else if (job.Kind == DelegatedTriageService.JobKind)
        {
            triage = JsonSerializer.Deserialize<DelegatedTriageJob>(job.PayloadJson, Json)
                ?? throw new DomainException(ErrorCode.SourceChanged);
            if (job.BindingSha256 != Sha256Hex.Of(job.PayloadJson).Value || triage.Binding.Source.ProjectId != project)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            sessionId = triage.Binding.SessionId;
        }
        else
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var epoch = await db.LineageCoordinationEpochs.SingleOrDefaultAsync(e =>
            e.ProjectId == project && e.ChildSessionId == sessionId, cancellation);
        if (epoch is null)
        {
            return null;
        }

        var authority = await EfLineageRepairStore.FindAsync(db, project, epoch.AuthorizationId, cancellation);
        var convergence = await LineageRepairEvidence.ReadAsync(db, authority, cancellation);
        var handoff = await LineageCoordinationEpochStore.ReadCurrentAsync(db, authority, convergence, cancellation)
            ?? throw new DomainException(ErrorCode.SourceChanged);
        if (handoff.ChildSessionId != sessionId)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var pair = await CapturePairAsync(db, project, handoff, cancellation);
        if (pair is null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (triage is null && pair.Entries.Single(e => e.Origin.Reviewer == AgentRole.QaEngineer).Job.Id != predecessor)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var proposals = await ProposalsAsync(db, pair, create: triage is null, clock.GetUtcNow(), cancellation);
        if (triage is not null)
        {
            var proposal = proposals.SingleOrDefault(p => p.Id == triage.Binding.ProposalId)
                ?? throw new DomainException(ErrorCode.SourceChanged);
            var receipt = proposal.Decisions().SingleOrDefault(d => d.Delegated?.JobId == job.Id.Value)?.Delegated;
            if (receipt is null || receipt.Binding != triage.Binding)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }

        if (proposals.Sum(p => p.Snapshot().Findings.Count) > DelegatedTriageService.MaxPerSession)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        var next = await NextAsync(db, pair.Session, proposals, cancellation);
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return next;
    }

    private static async Task<LineageChildInvestigationRequest?> NextAsync(AppDbContext db, CollaborationSession session,
        IReadOnlyList<RepairProposal> proposals, CancellationToken cancellation)
    {
        var history = await db.Jobs.Where(j => j.ProjectId == session.ProjectId &&
            j.Kind == DelegatedTriageService.JobKind && j.PayloadJson.Contains(session.Id)).ToListAsync(cancellation);
        // A stopped or in-flight investigation never creates another job. The accepted prior decision is
        // not a license to replay a failed/interrupted occurrence after restart.
        if (history.Any(j => j.State != JobState.Succeeded))
        {
            return null;
        }

        foreach (var proposal in proposals)
        {
            var decisions = proposal.Decisions();
            if (decisions.Any(d => d.Delegated is null || d.Delegated.Binding.SessionId != session.Id ||
                d.Delegated.Binding.SessionRevision != session.Revision ||
                !history.Any(j => j.Id.Value == d.Delegated.JobId)))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var finding = proposal.Snapshot().Findings.FirstOrDefault(f => !decisions.Any(d =>
                d.Path == f.Reference.Path && d.FindingIndex == f.Reference.FindingIndex));
            if (finding is not null)
            {
                var requestId = CanonicalJson.Hash(new
                {
                    sessionId = session.Id,
                    proposalId = proposal.Id,
                    proposal.Revision,
                    finding.Reference.Path,
                    finding.Reference.FindingIndex,
                }).Value[..HexId.Length];
                return new(session.Id, new(requestId, session.Revision, session.BindingSha256, proposal.Id,
                    proposal.SnapshotSha256, proposal.TriageSha256, proposal.Revision,
                    finding.Reference.Path, finding.Reference.FindingIndex));
            }
        }

        return null;
    }

    internal static async Task<LineageChildInvestigationView> ViewAsync(AppDbContext db, LineageRepairAuthorization authority,
        LineageCoordinationHandoff handoff, IReadOnlyList<LineageChildReviewView> reviews, CancellationToken cancellation)
    {
        if (reviews.Any(r => r.JobState is "Failed" or "Cancelled" or "Interrupted"))
        {
            return Empty("ReviewUnsuccessful", "FreshIndependentReviewUnsuccessful");
        }

        var pair = await CapturePairAsync(db, authority.ProjectId, handoff, cancellation);
        if (pair is null)
        {
            return Empty("AwaitingFreshReviews", null);
        }

        var count = pair.Findings.Sum(f => f.Count);
        if (count == 0)
        {
            // Static reports do not discharge the original recheck's outstanding concerns.
            return Empty("StaticReviewsNoFindings", "IndependentEvidenceDoesNotEstablishDelivery");
        }

        var proposals = await ProposalsAsync(db, pair, create: false, now: DateTimeOffset.UnixEpoch, cancellation,
            allowMissing: true);
        var classified = proposals.Sum(p => p.Decisions().Count);
        var plans = proposals.Select(p =>
        {
            var plan = AdaptiveRemediationPlan.Build(pair.Session, handoff.Child, pair.Source, p);
            return new AdaptiveRemediationView(plan, plan.Digest());
        }).ToArray();

        var history = await db.Jobs.Where(j => j.ProjectId == authority.ProjectId &&
            j.Kind == DelegatedTriageService.JobKind && j.PayloadJson.Contains(pair.Session.Id)).ToListAsync(cancellation);
        var allAccepted = proposals.SelectMany(p => p.Decisions()).All(d => d.Delegated is { } receipt &&
            receipt.Binding.SessionId == pair.Session.Id && receipt.Binding.SessionRevision == pair.Session.Revision &&
            history.Any(j => j.Id.Value == receipt.JobId && j.State == JobState.Succeeded));
        if (history.Any(j => j.State is JobState.Failed or JobState.Cancelled or JobState.Interrupted))
        {
            return new("InvestigationStopped", "ClassificationUnsuccessful", count, classified, plans, []);
        }

        if (count > DelegatedTriageService.MaxPerSession)
        {
            return new("InvestigationStopped", "FindingBudgetExceeded", count, classified, plans, []);
        }

        if (classified != count || !allAccepted)
        {
            return new("AwaitingInvestigation", null, count, classified, plans, []);
        }

        var actions = plans.SelectMany(p => p.Plan.Actions).ToArray();
        var allowed = authority.Approval().Scope.Root.AllowedPaths;
        var outside = actions.Any(a => a.Kind == "ScopedRepair" && !allowed.Contains(a.Path, StringComparer.Ordinal));
        var blocked = actions.Any(a => a.Kind is "InvestigateEvidence" or "ClarifySpecification" or "ProposePlanChange");
        string[] candidates = outside || blocked ? [] : plans.SelectMany(p => p.Plan.RepairCandidatePaths)
            .Distinct(StringComparer.Ordinal).Where(p => allowed.Contains(p, StringComparer.Ordinal))
            .Order(StringComparer.Ordinal).ToArray();
        return new(outside || blocked ? "NeedsOwnerDecision" : candidates.Length == 0 ? "NoRepairCandidates" : "ScopedRepairCandidate",
            outside ? "ConcernOutsideApprovedScope" : blocked ? "IndependentEvidenceOrOwnerDecisionRequired" : null,
            count, classified, plans, candidates);
    }

    /// <summary>Revalidate the pair at triage admission, pre-inference and publication. The model receives
    /// only bounded, static context; the host owns all scope and candidate decisions.</summary>
    internal static async Task<object?> EvidenceAsync(AppDbContext db, CollaborationSession session,
        RepairProposal proposal, string path, CancellationToken cancellation)
    {
        var epoch = await db.LineageCoordinationEpochs.SingleOrDefaultAsync(e =>
            e.ProjectId == session.ProjectId && e.ChildSessionId == session.Id, cancellation);
        if (epoch is null)
        {
            return null;
        }

        var authority = await EfLineageRepairStore.FindAsync(db, session.ProjectId, epoch.AuthorizationId, cancellation);
        var convergence = await LineageRepairEvidence.ReadAsync(db, authority, cancellation);
        var handoff = await LineageCoordinationEpochStore.ReadCurrentAsync(db, authority, convergence, cancellation)
            ?? throw new DomainException(ErrorCode.SourceChanged);
        var pair = await CapturePairAsync(db, session.ProjectId, handoff, cancellation)
            ?? throw new DomainException(ErrorCode.InvalidState);
        if (pair.Session.Id != session.Id || !pair.Reviews.Any(r => r.Id == proposal.ReviewId) ||
            pair.Findings.Sum(f => f.Count) > DelegatedTriageService.MaxPerSession)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var parent = await EfEngineeringVerificationReader.ReadAsync(db, session.ProjectId, handoff.Parent.RunId, cancellation);
        if (parent.State.SourceFingerprint() != handoff.Parent.SourceSha256 || parent.LineageSha256 != handoff.Parent.LineageSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var before = parent.State.Sources.SingleOrDefault(f => f.Path == path);
        var after = pair.Source.Sources.Single(f => f.Path == path);
        return new
        {
            handoffSha256 = handoff.Digest(),
            originalAuthoritySha256 = authority.ApprovalSha256,
            handoff.RepairJobId,
            handoff.RecheckJobId,
            handoff.RecheckVerdictsSha256,
            handoff.RemainingAdmissions,
            approvedPaths = authority.Approval().Scope.Root.AllowedPaths,
            remainingStaticConcerns = convergence.OpenConcerns.Take(16).ToArray(),
            sourceComparison = new
            {
                path,
                beforeSha256 = before?.Sha256,
                afterSha256 = after.Sha256,
                changed = before?.Sha256 != after.Sha256,
            },
            independentReviews = pair.Entries.Select((entry, index) => new
            {
                role = entry.Origin.Reviewer.ToString(),
                reviewId = entry.Job.Id.Value,
                bindingSha256 = entry.Job.BindingSha256,
                reportsSha256 = pair.Reviews[index].ReportsSha256,
                findingCount = pair.Findings[index].Count,
                samePathFindings = pair.Findings[index].Where(f => f.Finding.Path == path).Take(3).Select(f => new
                {
                    f.Finding.Severity,
                    f.Finding.Category,
                    requirement = Limit(f.Finding.Requirement),
                    evidence = Limit(f.Finding.Evidence),
                }),
            }),
            constraints = "Distinguish source defects from ambiguous requirements, plan changes and missing verification. " +
                "Parent-to-child hashes and fresh static reviews do not prove causation or executed tests. " +
                "Do not recommend source expansion beyond approved paths.",
        };
    }

    private static string Limit(string value) => value.Length <= 200 ? value : value[..200];
    private static LineageChildInvestigationView Empty(string state, string? reason) => new(state, reason, 0, 0, [], []);

    private sealed record Pair(CollaborationSession Session, EngineeringRunState Source,
        IReadOnlyList<EfLineageChildReviewStore.Entry> Entries, IReadOnlyList<LeadReviewRun> Reviews,
        IReadOnlyList<IReadOnlyList<FindingOccurrence>> Findings);

    private static async Task<Pair?> CapturePairAsync(AppDbContext db, ProjectId project, LineageCoordinationHandoff handoff,
        CancellationToken cancellation)
    {
        var entries = await EfLineageChildReviewStore.HistoryAsync(db, project, handoff.ChildSessionId, cancellation);
        if (entries.Count != 2 || entries.Any(e => e.Job.State != JobState.Succeeded))
        {
            return null;
        }

        var session = await EfCollaborationStore.FindAsync(db, project, handoff.ChildSessionId, cancellation);
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, handoff.Child.RunId, cancellation);
        var ordered = entries.OrderBy(e => e.Origin.Reviewer == AgentRole.LeadSoftwareEngineer ? 0 : 1).ToArray();
        var reviews = new List<LeadReviewRun>();
        var findings = new List<IReadOnlyList<FindingOccurrence>>();
        foreach (var entry in ordered)
        {
            var role = entry.Origin.Reviewer;
            if (entry.Origin.HandoffSha256 != handoff.Digest() || entry.Origin.Source != handoff.Child)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var review = await EfLeadReviewStore.FindAsync(db, project, entry.Job.Id, role, cancellation);
            var latest = await EfLeadReviewStore.ForRole(db, project, role).OrderByDescending(r => r.CreatedUtc)
                .ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellation);
            if (latest != review.Id || review.State != LeadReviewState.Reviewed)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            if (role == AgentRole.LeadSoftwareEngineer)
            {
                var reports = review.Reports();
                if (!await EfLeadReviewStore.CurrentAsync(db, review, role, reports, cancellation, source))
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                findings.Add(EngineeringIssueProjection.Lead(review.Id.Value, reports, current: true, latest: true));
            }
            else
            {
                var reports = review.QaReports();
                if (!await EfLeadReviewStore.CurrentAsync(db, review, role, reports, cancellation, source))
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                findings.Add(EngineeringIssueProjection.Qa(review.Id.Value, reports, current: true, latest: true));
            }

            reviews.Add(review);
        }

        return new(session, source.State, ordered, reviews, findings);
    }

    private static async Task<IReadOnlyList<RepairProposal>> ProposalsAsync(AppDbContext db, Pair pair, bool create,
        DateTimeOffset now, CancellationToken cancellation, bool allowMissing = false)
    {
        var proposals = new List<RepairProposal>();
        for (var i = 0; i < pair.Reviews.Count; i++)
        {
            if (pair.Findings[i].Count == 0)
            {
                continue;
            }

            var review = pair.Reviews[i];
            var prior = await db.RepairProposals.SingleOrDefaultAsync(p => p.ProjectId == pair.Session.ProjectId &&
                p.ReviewId == review.Id, cancellation);
            var rebuilt = RepairProposal.Create(pair.Session.ProjectId, review, pair.Entries[i].Origin.Reviewer,
                pair.Source, pair.Findings[i], now);
            if (prior is null)
            {
                if (!create)
                {
                    if (allowMissing)
                    {
                        continue;
                    }

                    throw new DomainException(ErrorCode.SourceChanged);
                }

                prior = rebuilt;
                db.RepairProposals.Add(prior);
                db.ActivityEvents.Add(ActivityEvent.Create(pair.Session.ProjectId, "RepairRequested", now,
                    new ActivityDetails(ActivityActor.Host, ReferenceType: "RepairProposal", ReferenceId: prior.Id,
                        SourceSha256: pair.Session.SourceSha256)));
            }
            else
            {
                if (prior.SnapshotSha256 != rebuilt.SnapshotSha256)
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                await EfDelegatedTriageStore.RequireReceiptsAsync(db, prior, cancellation);
            }

            proposals.Add(prior);
        }

        return proposals;
    }
}
