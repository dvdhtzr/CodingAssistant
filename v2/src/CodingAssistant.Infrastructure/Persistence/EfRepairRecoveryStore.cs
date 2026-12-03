using System.Text.Json;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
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

    private sealed record LineageCycle(JobId Id, string ChildRunId);

    public async Task<string?> OriginProposalAsync(ProjectId project, string childRunId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var jobs = await context.Jobs.AsNoTracking()
            .Where(j => j.ProjectId == project && j.Kind == RepairCycleHandler.JobKind)
            .OrderBy(j => j.CreatedUtc).ThenBy(j => j.Id).ToListAsync(cancellation);
        return jobs.Select(Read).FirstOrDefault(b => b.ChildRunId == childRunId)?.ProposalId;
    }

    public async Task<RepairRecoveryHistory> HistoryAsync(ProjectId project, string proposalId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var proposal = await context.RepairProposals.SingleOrDefaultAsync(p => p.ProjectId == project && p.Id == proposalId,
            cancellation) ?? throw new DomainException(ErrorCode.NotFound);

        var defects = proposal.Decisions().Where(d => d.Classification == "ImplementationDefect").ToArray();
        var previous = defects.Select(d => new RepairCycleFinding(d.Path, Grounded: true, Blocking: true)).ToArray();
        var openPaths = defects.Select(d => d.Path).Distinct(StringComparer.Ordinal).ToArray();
        var outcomes = new List<RepairProgressOutcome>();
        var inFlight = false;

        var lineage = await LineageAsync(context, project, proposal.RunId, cancellation);
        foreach (var cycle in lineage)
        {
            var recheck = await context.RepairRechecks.Where(r => r.CycleId == cycle.Id)
                .OrderByDescending(r => r.CreatedUtc).FirstOrDefaultAsync(cancellation);
            if (recheck?.VerdictsJson is null)
            {
                inFlight = true;
                break;
            }

            var verdicts = JsonSerializer.Deserialize<List<RepairRecheckFindingView>>(recheck.VerdictsJson, Json) ?? [];
            var open = verdicts.Where(v => v.Verdict == "NotAddressed").ToArray();
            var current = open.Select(v => new RepairCycleFinding(v.Path, Grounded: true, Blocking: true)).ToArray();
            outcomes.Add(RepairProgress.Evaluate(previous, current));
            previous = current;
            openPaths = open.Select(v => v.Path).Distinct(StringComparer.Ordinal).ToArray();
        }

        var childRuns = lineage.Select(c => c.ChildRunId).ToArray();
        var alternate = await context.EngineeringRuns.AnyAsync(r => childRuns.Contains(r.Id) &&
            r.Strategy == RepairStrategies.Alternate, cancellation);
        // The newest cycle's child run is the repaired source the alternate-strategy review would start from.
        string? latestRunId = null;
        string? latestSha = null;
        if (lineage.Count > 0)
        {
            latestRunId = lineage[^1].ChildRunId;
            latestSha = (await EfEngineeringStore.LoadAsync(context, project, latestRunId, cancellation)).SourceFingerprint();
        }

        return new RepairRecoveryHistory(outcomes, alternate, openPaths, inFlight, latestRunId, latestSha);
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
                .Where(b => frontier.Contains(b.Binding.ParentRunId) && found.All(f => f.Id != b.Job.Id))
                .Select(b => new LineageCycle(b.Job.Id, b.Binding.ChildRunId))
                .Take(RepairRecovery.Budget - found.Count)
                .ToList();
            found.AddRange(next);
            frontier = next.Select(c => c.ChildRunId).ToHashSet(StringComparer.Ordinal);
        }

        return found;
    }

    private static RepairCycleBinding Read(Job job) =>
        JsonSerializer.Deserialize<RepairCycleJob>(job.PayloadJson, Json)?.Binding ?? throw new DomainException(ErrorCode.InvalidState);
}
