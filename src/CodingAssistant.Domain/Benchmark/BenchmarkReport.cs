using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Benchmark;

/// <summary>
/// Where a figure came from. These are never mixed in one report: a model-free control and a trial on
/// the pinned model are different claims, and a sandbox stands in for neither.
/// </summary>
public enum BenchmarkEvidenceKind
{
    /// <summary>No inference at all: the scorer's own controls.</summary>
    ModelFree = 0,

    /// <summary>A stand-in for a run, which is never evidence about the model.</summary>
    Sandbox = 1,

    /// <summary>The pinned model, on the owner's host, under the plan.</summary>
    ActualModel = 2,
}

/// <summary>Why trials in one arm did not pass, by the scorer's own words, with counts.</summary>
public sealed record BenchmarkFailureCategory(BenchmarkArm Arm, string Reason, int Criteria, int Trials);

/// <summary>
/// The middle of what an arm spent: seconds, inference calls, tokens and repair attempts. A median is
/// absent rather than zero when a trial in the arm did not record that figure, and each says how many
/// trials it was taken over.
/// </summary>
public sealed record BenchmarkMedians(BenchmarkArm Arm, int ElapsedSeconds, int InferenceCalls, int? Tokens,
    int? RepairAttempts, int Trials);

/// <summary>
/// One baseline report: the paired readback, the failure categories beneath it, each arm's medians, and
/// the figures this harness cannot produce. The unavailable figures are named in the report rather than
/// left out of it, because a report that is silent about what it did not measure reads as complete.
/// </summary>
public sealed record BenchmarkReport(string ReportId, BenchmarkEvidenceKind Kind, BenchmarkRollup Rollup,
    IReadOnlyList<BenchmarkFailureCategory> Failures, IReadOnlyList<BenchmarkMedians> Medians,
    IReadOnlyList<string> UnavailableFigures)
{
    public const string Tokens = "tokens";
    public const string RepairAttempts = "repair attempts";

    /// <summary>
    /// The report these trials produce. It recomputes every outcome through the trusted scorer rather
    /// than taking one from a caller, so a report cannot state a result the scorer would not.
    /// </summary>
    public static BenchmarkReport Compose(BenchmarkCohort cohort, BenchmarkPlan plan,
        IReadOnlyList<BenchmarkRun> runs, IReadOnlyList<BenchmarkEvidence> evidence,
        BenchmarkEvidenceKind kind, string reportId)
    {
        ArgumentNullException.ThrowIfNull(cohort);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(evidence);
        _ = HexId.Require(reportId);
        if (!Enum.IsDefined(kind))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var rollup = BenchmarkPairing.Rollup(cohort, plan, runs, evidence);
        var scored = plan.Trials
            .Select(slot => (slot, run: runs.FirstOrDefault(run => run.Order == slot.Order &&
                run.CaseId == slot.CaseId && run.Arm == slot.Arm && run.Repeat == slot.Repeat)))
            .Where(pair => pair.run is not null)
            .Select(pair => (pair.slot, score: BenchmarkScoring.Score(cohort, pair.run!,
                [.. evidence.Where(row => row.ProjectId == pair.run!.ProjectId &&
                    row.ArtifactSha256 == pair.run.ArtifactSha256)])))
            .ToArray();

        var medians = Middles(cohort, plan, runs).ToArray();
        return new BenchmarkReport(reportId, kind, rollup, [.. Categories(cohort, scored)], medians,
            [.. Unavailable(medians)]);
    }

    /// <summary>
    /// True when another report of the same trials came to the same readback. Reproduction is compared
    /// on the readback's digest and the arms' totals, not on the report identity, which differs by
    /// construction.
    /// </summary>
    public bool Reproduces(BenchmarkReport other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Kind == other.Kind &&
            Rollup.PlanSha256 == other.Rollup.PlanSha256 &&
            Rollup.CohortSha256 == other.Rollup.CohortSha256 &&
            Rollup.Revision == other.Rollup.Revision &&
            Digest() == other.Digest();
    }

    /// <summary>The digest of what the report states, with the report's own identity left out of it.</summary>
    public string Digest() => CanonicalJson.Hash(new
    {
        protocol = "codingassistant-benchmark-report-v1",
        kind = Kind,
        plan = Rollup.PlanSha256,
        cohort = Rollup.CohortSha256,
        revision = Rollup.Revision,
        pairs = Rollup.Pairs.OrderBy(pair => pair.PairId, StringComparer.Ordinal).Select(pair => new
        {
            pair.PairId,
            pair.Complete,
            pair.Discordant,
            slots = pair.Slots.OrderBy(slot => slot.Order).Select(slot => new { slot.Order, slot.Arm, slot.Outcome }),
        }),
        arms = Rollup.Arms.OrderBy(totals => totals.Arm),
        families = Rollup.Families.OrderBy(family => family.Family, StringComparer.Ordinal)
            .ThenBy(family => family.Arm),
        failures = Failures.OrderBy(entry => entry.Arm).ThenBy(entry => entry.Reason, StringComparer.Ordinal),
        medians = Medians.OrderBy(entry => entry.Arm),
        refusals = Rollup.Refusals,
        unavailable = UnavailableFigures,
    }).Value;

    private static IEnumerable<BenchmarkFailureCategory> Categories(BenchmarkCohort cohort,
        IReadOnlyList<(BenchmarkTrialSlot Slot, BenchmarkScore Score)> scored) =>
        from arm in cohort.Arms.Order()
        let within = scored.Where(entry => entry.Slot.Arm == arm).ToArray()
        from reason in within
            .SelectMany(entry => entry.Score.Criteria)
            .Where(criterion => criterion.Outcome != BenchmarkOutcome.Pass)
            .Select(criterion => criterion.Reason)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
        select new BenchmarkFailureCategory(arm, reason,
            within.SelectMany(entry => entry.Score.Criteria)
                .Count(criterion => criterion.Outcome != BenchmarkOutcome.Pass && criterion.Reason == reason),
            within.Count(entry => entry.Score.Criteria
                .Any(criterion => criterion.Outcome != BenchmarkOutcome.Pass && criterion.Reason == reason)));

    private static IEnumerable<BenchmarkMedians> Middles(BenchmarkCohort cohort, BenchmarkPlan plan,
        IReadOnlyList<BenchmarkRun> runs) =>
        from arm in cohort.Arms.Order()
        let orders = plan.Trials.Where(trial => trial.Arm == arm).Select(trial => trial.Order).ToHashSet()
        let within = runs.Where(run => orders.Contains(run.Order) && run.Arm == arm).ToArray()
        select new BenchmarkMedians(arm, Middle([.. within.Select(run => run.ElapsedSeconds)]),
            Middle([.. within.Select(run => run.InferenceCalls)]),
            Recorded(within, run => run.Effort.Tokens), Recorded(within, run => run.RepairAttempts),
            within.Length);

    /// <summary>
    /// Which required figures this report cannot state. It is read from the trials, not declared: a
    /// figure every trial recorded is measured, and one any trial left out is not.
    /// </summary>
    private static IEnumerable<string> Unavailable(IReadOnlyList<BenchmarkMedians> medians)
    {
        if (medians.Count == 0 || medians.Any(entry => entry.Tokens is null))
        {
            yield return Tokens;
        }

        if (medians.Count == 0 || medians.Any(entry => entry.RepairAttempts is null))
        {
            yield return RepairAttempts;
        }
    }

    /// <summary>The median of a figure, or nothing when a trial in the arm did not record it.</summary>
    private static int? Recorded(IReadOnlyList<BenchmarkRun> runs, Func<BenchmarkRun, int?> figure) =>
        runs.Count > 0 && runs.All(run => figure(run) is not null)
            ? Middle([.. runs.Select(run => figure(run)!.Value)])
            : null;

    /// <summary>The lower of the two middle values on an even count: a median, never an average.</summary>
    private static int Middle(IReadOnlyList<int> values)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.Order().ToArray();
        return sorted[(sorted.Length - 1) / 2];
    }
}
