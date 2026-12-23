using System.Text.Json;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Reads a proposal's repair lineage: the repair cycles that descend from its run, in creation order, with each
/// completed recheck's open findings. Read-only. Lineage follows the cycle's parent and child run, so a cycle admitted
/// from a later proposal on a child run belongs to the same history.
/// </summary>
internal sealed class EfRepairRecoveryStore(IDbContextFactory<AppDbContext> contexts) : IRepairRecoveryStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record LineageCycle(Job Job, RepairCycleBinding Binding);

    public async Task<string?> OriginProposalAsync(ProjectId project, string childRunId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var jobs = await context.Jobs.AsNoTracking()
            .Where(j => j.ProjectId == project && j.Kind == RepairCycleHandler.JobKind)
            .OrderBy(j => j.CreatedUtc).ThenBy(j => j.Id).ToListAsync(cancellation);
        var origin = jobs.Select(Read).FirstOrDefault(b => b.ChildRunId == childRunId && b.DelegatedOrigin is null)?.ProposalId;
        // A Quality reset keeps the repaired source but deletes the proposal, so a later review starts a new history.
        return origin is not null && await context.RepairProposals.AnyAsync(p => p.ProjectId == project && p.Id == origin,
            cancellation) ? origin : null;
    }

    public async Task<RepairRecoveryHistory> HistoryAsync(ProjectId project, string proposalId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var proposal = await context.RepairProposals.SingleOrDefaultAsync(p => p.ProjectId == project && p.Id == proposalId,
            cancellation) ?? throw new DomainException(ErrorCode.NotFound);

        var lineage = await LineageAsync(context, project, proposal.RunId, cancellation);
        return await EvaluateAsync(context, project, proposal, lineage, cancellation);
    }

    internal static async Task<RepairRecoveryHistory> ExactHistoryAsync(AppDbContext context, ProjectId project,
        IReadOnlyList<Job> jobs, CancellationToken cancellation)
    {
        if (jobs.Count == 0)
        {
            return new([], false, []);
        }

        var lineage = jobs.Select(job => new LineageCycle(job, Read(job))).ToArray();
        var proposal = await EfRepairProposalStore.FindAsync(context, project, lineage[0].Binding.ProposalId, cancellation);
        return await EvaluateAsync(context, project, proposal, lineage, cancellation);
    }

    private static async Task<RepairRecoveryHistory> EvaluateAsync(AppDbContext context, ProjectId project,
        RepairProposal proposal, IReadOnlyList<LineageCycle> lineage, CancellationToken cancellation)
    {
        var previous = ClassifiedBlocking(proposal);
        var outcomes = new List<RepairProgressOutcome>();
        var inFlight = false;
        RepairRecoveryStop? stopped = null;

        foreach (var cycle in lineage)
        {
            var binding = cycle.Binding;
            if (binding.ProjectId != project.Value || binding.Digest() != cycle.Job.BindingSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var cycleProposal = await context.RepairProposals.SingleOrDefaultAsync(p =>
                p.ProjectId == project && p.Id == binding.ProposalId, cancellation)
                ?? throw new DomainException(ErrorCode.NotFound);
            if (cycleProposal.RunId != binding.ParentRunId || cycleProposal.SnapshotSha256 != binding.ProposalSha256 ||
                cycleProposal.TriageSha256 != binding.TriageSha256 || cycleProposal.Revision != binding.TriageRevision)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            // A failed, interrupted or owner-cancelled job requires explicit intervention,
            // not an automatic alternate repair or an indefinitely "in flight" status.
            if (IsStopped(cycle.Job.State))
            {
                outcomes.Add(RepairProgressOutcome.NoProgress);
                stopped = new(RepairEscalationReason.RepairCycleUnsuccessful, cycle.Job.State.ToString());
                break;
            }

            var recheck = await context.RepairRechecks.SingleOrDefaultAsync(r =>
                r.ProjectId == project && r.CycleId == cycle.Job.Id, cancellation);
            if (recheck is null)
            {
                inFlight = true;
                break;
            }

            var recheckJob = await context.Jobs.SingleAsync(j => j.ProjectId == project &&
                j.Id == recheck.Id && j.Kind == RepairRecheckHandler.JobKind, cancellation);
            if (recheckJob.BindingSha256 != recheck.BindingSha256 ||
                Sha256Hex.Of(recheckJob.PayloadJson).Value != recheck.BindingSha256 ||
                JsonSerializer.Deserialize<RepairRecheckJob>(recheckJob.PayloadJson, Json) is not { } recheckBinding ||
                recheckBinding.CycleId != cycle.Job.Id.Value || recheckBinding.CycleBindingSha256 != binding.Digest())
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            if (recheck.VerdictsJson is null)
            {
                if (IsStopped(recheckJob.State) || recheckJob.State == JobState.Succeeded)
                {
                    outcomes.Add(RepairProgressOutcome.NoProgress);
                    stopped = new(RepairEscalationReason.RepairRecheckUnsuccessful, recheckJob.State.ToString());
                }
                else
                {
                    inFlight = true;
                }

                break;
            }

            if (cycle.Job.State != JobState.Succeeded ||
                Sha256Hex.Of(recheck.VerdictsJson).Value != recheck.VerdictsSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var snapshot = cycleProposal.Snapshot();
            var verdicts = JsonSerializer.Deserialize<List<RepairRecheckFindingView>>(recheck.VerdictsJson, Json)
                ?? throw new DomainException(ErrorCode.InvalidState);
            if (verdicts.Count != snapshot.Findings.Count ||
                verdicts.Select(v => (v.ReviewId, v.Path, v.FindingIndex, v.Origin)).Distinct().Count() != verdicts.Count ||
                verdicts.Any(v => !snapshot.Findings.Any(f => Matches(f, v))))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            // Only an exact Addressed verdict passing the deterministic excerpt gate
            // removes a concern from progress accounting. This never closes an issue.
            var current = new Dictionary<string, EngineeringFinding>(previous, StringComparer.Ordinal);
            foreach (var finding in ClassifiedBlocking(cycleProposal))
            {
                var matching = snapshot.Findings.Where(f => ConcernKey(f.Finding) == finding.Key).ToArray();
                if (matching.All(f => verdicts.Any(v => Matches(f, v) &&
                    v.Gate == RepairRecheckGate.Passed && v.Verdict == "Addressed")))
                {
                    current.Remove(finding.Key);
                }
                else
                {
                    current[finding.Key] = finding.Value;
                }
            }

            // A later exact-source Lead/QA review can reveal a new blocking concern,
            // even on the same file. It informs progress, never repair admission. A concern the
            // owner has classified as something other than a defect is answered and does not count.
            foreach (var finding in await ChildConcernsAsync(context, project, binding.ChildRunId, cancellation))
            {
                current[ConcernKey(finding)] = finding;
            }

            outcomes.Add(RepairProgress.Evaluate(
                previous.Keys.Select(k => new RepairCycleFinding(k, Grounded: true, Blocking: true)).ToArray(),
                current.Keys.Select(k => new RepairCycleFinding(k, Grounded: true, Blocking: true)).ToArray()));
            previous = current;
        }

        var childRuns = lineage.Select(c => c.Binding.ChildRunId).ToArray();
        var alternate = await context.EngineeringRuns.AnyAsync(r => r.ProjectId == project && childRuns.Contains(r.Id) &&
            r.Strategy == RepairStrategies.Alternate, cancellation);
        string? latestRunId = null;
        string? latestSha = null;
        if (lineage.Count > 0)
        {
            latestRunId = lineage[^1].Binding.ChildRunId;
            latestSha = (await EfEngineeringStore.LoadAsync(context, project, latestRunId, cancellation)).SourceFingerprint();
        }

        var openPaths = previous.Values.Select(f => f.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new RepairRecoveryHistory(outcomes, alternate, openPaths, inFlight, latestRunId, latestSha, stopped);
    }

    private static bool IsStopped(JobState state) => state is JobState.Failed or JobState.Interrupted or JobState.Cancelled;

    private static bool Matches(RepairFinding finding, RepairRecheckFindingView verdict) =>
        finding.Reference.ReviewId == verdict.ReviewId && finding.Reference.Path == verdict.Path &&
        finding.Reference.FindingIndex == verdict.FindingIndex && finding.Finding.Origin == verdict.Origin;

    private static bool IsBlocking(EngineeringFinding finding) =>
        finding.Severity is "Critical" or "Major" && !string.IsNullOrWhiteSpace(finding.SourceExcerpt);

    // Evidence identity is stable across child source hashes and review IDs; line shifts
    // alone do not manufacture a new concern. Changed requirement or evidence is conservative.
    internal static string ConcernKey(EngineeringFinding finding) => CanonicalJson.Hash(new
    {
        finding.Origin,
        finding.Path,
        finding.Category,
        finding.CriterionId,
        finding.Requirement,
        finding.SourceExcerpt,
    }).Value;

    internal static Dictionary<string, EngineeringFinding> ClassifiedBlocking(RepairProposal proposal)
    {
        var snapshot = proposal.Snapshot();
        var defects = proposal.Decisions().Where(d => d.Classification == "ImplementationDefect").ToArray();
        return snapshot.Findings.Where(f => IsBlocking(f.Finding) && defects.Any(d =>
                d.IssueId == f.IssueId && d.Path == f.Reference.Path && d.FindingIndex == f.Reference.FindingIndex))
            .Select(f => f.Finding).DistinctBy(ConcernKey).ToDictionary(ConcernKey, StringComparer.Ordinal);
    }

    private static async Task<IReadOnlyList<EngineeringFinding>> ChildConcernsAsync(AppDbContext context,
        ProjectId project, string childRunId, CancellationToken cancellation)
    {
        var findings = new List<EngineeringFinding>();
        // Historical children are no longer the latest source after another repair is admitted.
        // Capture their exact persisted lineage explicitly, as the pinned-parent repair gate does.
        // CurrentAsync still checks the binding, source fingerprint, provenance and accepted leases.
        var source = await EfEngineeringVerificationReader.ReadAsync(context, project, childRunId, cancellation);
        var proposals = await context.RepairProposals.Where(p => p.ProjectId == project && p.RunId == childRunId)
            .ToListAsync(cancellation);
        var answered = proposals.SelectMany(p => p.Decisions()
            .Where(d => d.Delegated is null && RepairRecheckGate.SettledByOwner(d.Classification))
            .Select(d => (p.ReviewId.Value, d.Path, d.FindingIndex))).ToHashSet();
        foreach (var role in new[] { AgentRole.LeadSoftwareEngineer, AgentRole.QaEngineer })
        {
            var review = await EfLeadReviewStore.ForRole(context, project, role).Where(r => r.RunId == childRunId)
                .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellation);
            if (review is not { State: LeadReviewState.Reviewed })
            {
                continue;
            }

            IReadOnlyList<FindingOccurrence> occurrences;
            if (role == AgentRole.LeadSoftwareEngineer)
            {
                var reports = review.Reports();
                if (!await EfLeadReviewStore.CurrentAsync(context, review, role, reports, cancellation, source, pinnedParent: true))
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                occurrences = EngineeringIssueProjection.Lead(review.Id.Value, reports, current: true, latest: true);
            }
            else
            {
                var reports = review.QaReports();
                if (!await EfLeadReviewStore.CurrentAsync(context, review, role, reports, cancellation, source, pinnedParent: true))
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                occurrences = EngineeringIssueProjection.Qa(review.Id.Value, reports, current: true, latest: true);
            }

            findings.AddRange(occurrences
                .Where(o => !answered.Contains((o.Reference.ReviewId, o.Reference.Path, o.Reference.FindingIndex)))
                .Select(o => o.Finding).Where(IsBlocking));
        }

        return findings;
    }

    private static async Task<IReadOnlyList<LineageCycle>> LineageAsync(AppDbContext context, ProjectId project, string rootRunId,
        CancellationToken cancellation)
    {
        var jobs = await context.Jobs.AsNoTracking()
            .Where(j => j.ProjectId == project && j.Kind == RepairCycleHandler.JobKind)
            .OrderBy(j => j.CreatedUtc).ThenBy(j => j.Id).ToListAsync(cancellation);
        var bindings = jobs.Select(j => (Job: j, Binding: Read(j))).ToArray();

        var found = new List<LineageCycle>();
        var frontier = new HashSet<string>([rootRunId], StringComparer.Ordinal);
        while (frontier.Count > 0 && found.Count < RepairRecovery.Budget)
        {
            var next = bindings
                .Where(b => frontier.Contains(b.Binding.ParentRunId) && found.All(f => f.Job.Id != b.Job.Id))
                .Select(b => new LineageCycle(b.Job, b.Binding))
                .Take(RepairRecovery.Budget - found.Count)
                .ToList();
            found.AddRange(next);
            frontier = next.Select(c => c.Binding.ChildRunId).ToHashSet(StringComparer.Ordinal);
        }

        return found;
    }

    private static RepairCycleBinding Read(Job job) =>
        JsonSerializer.Deserialize<RepairCycleJob>(job.PayloadJson, Json)?.Binding ?? throw new DomainException(ErrorCode.InvalidState);
}
