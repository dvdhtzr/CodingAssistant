namespace CodingAssistant.Domain.Benchmark;

/// <summary>One slot's result: what was meant to run there, and what came of it, or nothing at all.</summary>
public sealed record BenchmarkSlotOutcome(int Order, BenchmarkArm Arm, BenchmarkOutcome? Outcome, string Reason);

/// <summary>
/// One pair. <see cref="Complete"/> is false when either side produced no usable trial, and the pair
/// still appears: a pair dropped from the readback is a denominator quietly made smaller.
/// </summary>
public sealed record BenchmarkPairOutcome(string PairId, string CaseId, string Family, int Repeat,
    IReadOnlyList<BenchmarkSlotOutcome> Slots, bool Complete, bool Discordant);

/// <summary>
/// Everything one arm spent and came to. Counts and seconds only: no text from any run. Tokens and
/// repair attempts are absent rather than zero when any trial in the arm did not record them, because
/// a total that skips a trial is not this arm's total.
/// </summary>
public sealed record BenchmarkArmTotals(BenchmarkArm Arm, int Attempted, int Pass, int Fail, int Blocked,
    int Timeout, int ProtocolError, int Missing, long InferenceCalls, long ElapsedSeconds, long? Tokens,
    long? RepairAttempts);

/// <summary>One family's pass counts per arm, so a rollup cannot hide where a difference came from.</summary>
public sealed record BenchmarkFamilyTotals(string Family, BenchmarkArm Arm, int Complete, int Pass);

/// <summary>
/// The paired readback for one plan: every pair, every arm's totals and effort, the families beneath
/// them, and the refusals that kept a run out. It states counts and denominators and nothing more —
/// there is no rate in it that hides how many trials it was taken over, and no claim beyond the cohort.
/// </summary>
public sealed record BenchmarkRollup(string PlanSha256, string CohortSha256, int Revision,
    IReadOnlyList<BenchmarkPairOutcome> Pairs, IReadOnlyList<BenchmarkArmTotals> Arms,
    IReadOnlyList<BenchmarkFamilyTotals> Families, int PairsComplete, int PairsIncomplete,
    IReadOnlyList<string> Refusals)
{
    /// <summary>
    /// The paired difference in percentage points, over the complete pairs alone, or nothing. Both
    /// sides are counted on the same pairs: a pass from a pair whose other half never ran is in the
    /// arm's totals, where it belongs, but it is not half of a comparison. With no complete pair, or an
    /// arm that is not in this plan, there is no paired difference to state, and null says so rather
    /// than a number saying nothing.
    /// </summary>
    public decimal? DifferencePercentagePoints(BenchmarkArm from, BenchmarkArm to)
    {
        var complete = Pairs.Where(pair => pair.Complete).ToArray();
        if (complete.Length == 0 || from == to ||
            !Arms.Any(totals => totals.Arm == from) || !Arms.Any(totals => totals.Arm == to))
        {
            return null;
        }

        int Passed(BenchmarkArm arm) => complete.Count(pair =>
            pair.Slots.Any(slot => slot.Arm == arm && slot.Outcome == BenchmarkOutcome.Pass));

        return ((decimal)Passed(to) - Passed(from)) * 100 / complete.Length;
    }
}

/// <summary>
/// Pairs the trials of a plan with the trusted scores of their runs. It judges nothing itself: every
/// outcome here comes from <see cref="BenchmarkScoring"/>, and this only decides which trial belongs in
/// which slot and refuses the ones that belong in none. It starts nothing and schedules nothing.
/// </summary>
public static class BenchmarkPairing
{
    public const string NoRun = "no run was recorded for this slot";
    public const string Repeated = "more than one run was recorded for this slot";
    public const string Outside = "a run was recorded that the plan has no slot for";
    public const string SharedProject = "a project was used for more than one trial, so no reset is proven";
    public const string OtherPlan = "a run is bound to another cohort digest or revision";

    /// <summary>
    /// The readback for this plan. Every slot in the plan appears, whether or not a run reached it, and
    /// every run that cannot be placed in exactly one slot is refused by name rather than dropped.
    /// </summary>
    public static BenchmarkRollup Rollup(BenchmarkCohort cohort, BenchmarkPlan plan,
        IReadOnlyList<BenchmarkRun> runs, IReadOnlyList<BenchmarkEvidence> evidence)
    {
        ArgumentNullException.ThrowIfNull(cohort);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(evidence);
        _ = plan.Require(cohort);

        var refusals = new SortedSet<string>(StringComparer.Ordinal);
        var placed = Place(cohort, plan, runs, refusals);
        var pairs = plan.Trials
            .GroupBy(trial => trial.PairId, StringComparer.Ordinal)
            .Select(group => Pair(cohort, [.. group.OrderBy(trial => trial.Order)], placed, evidence))
            .OrderBy(pair => pair.PairId, StringComparer.Ordinal)
            .ToArray();

        var complete = pairs.Count(pair => pair.Complete);
        return new BenchmarkRollup(plan.Digest(), plan.CohortSha256, plan.Revision, pairs,
            [.. cohort.Arms.Order().Select(arm => Totals(arm, pairs, placed))],
            [.. Families(pairs, cohort)], complete, pairs.Length - complete, [.. refusals]);
    }

    /// <summary>
    /// Puts each run in the one slot it claims, and refuses the rest. A run outside the plan, two runs
    /// for one slot, and a project shared between trials each void the slots involved: a reset that
    /// cannot be shown did not happen for the purposes of this readback.
    /// </summary>
    private static Dictionary<int, BenchmarkRun> Place(BenchmarkCohort cohort, BenchmarkPlan plan,
        IReadOnlyList<BenchmarkRun> runs, SortedSet<string> refusals)
    {
        var placed = new Dictionary<int, BenchmarkRun>();
        var repeated = new HashSet<int>();
        foreach (var run in runs)
        {
            if (run.CohortSha256 != plan.CohortSha256 || run.Revision != plan.Revision)
            {
                _ = refusals.Add(OtherPlan);
                continue;
            }

            var slot = plan.Trials.FirstOrDefault(trial => trial.Order == run.Order &&
                trial.CaseId == run.CaseId && trial.Repeat == run.Repeat && trial.Arm == run.Arm);
            if (slot is null)
            {
                _ = refusals.Add(Outside);
                continue;
            }

            if (!placed.TryAdd(slot.Order, run.Require(cohort)))
            {
                _ = refusals.Add(Repeated);
                _ = repeated.Add(slot.Order);
            }
        }

        foreach (var shared in placed
            .GroupBy(entry => entry.Value.ProjectId, StringComparer.Ordinal)
            .Where(group => group.Count() > 1))
        {
            _ = refusals.Add(SharedProject);
            foreach (var entry in shared)
            {
                _ = repeated.Add(entry.Key);
            }
        }

        foreach (var order in repeated)
        {
            _ = placed.Remove(order);
        }

        return placed;
    }

    private static BenchmarkPairOutcome Pair(BenchmarkCohort cohort, IReadOnlyList<BenchmarkTrialSlot> slots,
        Dictionary<int, BenchmarkRun> placed, IReadOnlyList<BenchmarkEvidence> evidence)
    {
        var outcomes = slots.Select(slot => placed.TryGetValue(slot.Order, out var run)
            ? Judged(cohort, slot, run, evidence)
            : new BenchmarkSlotOutcome(slot.Order, slot.Arm, null, NoRun)).ToArray();

        var complete = outcomes.All(outcome => outcome.Outcome is not null);

        // A pair is discordant only when both halves were judged and disagree. A timeout against a pass
        // is not a disagreement about quality: one half never reached judgement at all.
        var judged = outcomes.Where(outcome => outcome.Outcome is BenchmarkOutcome.Pass or BenchmarkOutcome.Fail)
            .ToArray();
        var discordant = complete && judged.Length == slots.Count &&
            judged.Select(outcome => outcome.Outcome).Distinct().Count() > 1;

        return new BenchmarkPairOutcome(slots[0].PairId, slots[0].CaseId,
            cohort.Case(slots[0].CaseId).Family, slots[0].Repeat, outcomes, complete, discordant);
    }

    private static BenchmarkSlotOutcome Judged(BenchmarkCohort cohort, BenchmarkTrialSlot slot,
        BenchmarkRun run, IReadOnlyList<BenchmarkEvidence> evidence)
    {
        var score = BenchmarkScoring.Score(cohort, run,
            [.. evidence.Where(row => row.ProjectId == run.ProjectId && row.ArtifactSha256 == run.ArtifactSha256)]);
        return new BenchmarkSlotOutcome(slot.Order, slot.Arm, score.Outcome, score.Reason);
    }

    private static BenchmarkArmTotals Totals(BenchmarkArm arm, IReadOnlyList<BenchmarkPairOutcome> pairs,
        Dictionary<int, BenchmarkRun> placed)
    {
        var slots = pairs.SelectMany(pair => pair.Slots).Where(slot => slot.Arm == arm).ToArray();
        var effort = slots.Where(slot => placed.ContainsKey(slot.Order)).Select(slot => placed[slot.Order]).ToArray();
        int Count(BenchmarkOutcome outcome) => slots.Count(slot => slot.Outcome == outcome);

        return new BenchmarkArmTotals(arm, slots.Length, Count(BenchmarkOutcome.Pass),
            Count(BenchmarkOutcome.Fail), Count(BenchmarkOutcome.Blocked), Count(BenchmarkOutcome.Timeout),
            Count(BenchmarkOutcome.ProtocolError), slots.Count(slot => slot.Outcome is null),
            effort.Sum(run => (long)run.InferenceCalls), effort.Sum(run => (long)run.ElapsedSeconds),
            Total(effort, run => run.Effort.Tokens), Total(effort, run => run.RepairAttempts));
    }

    /// <summary>A total over the arm's trials, or nothing at all if any one of them did not record it.</summary>
    private static long? Total(IReadOnlyList<BenchmarkRun> runs, Func<BenchmarkRun, int?> figure) =>
        runs.Count > 0 && runs.All(run => figure(run) is not null)
            ? runs.Sum(run => (long)figure(run)!.Value)
            : null;

    private static IEnumerable<BenchmarkFamilyTotals> Families(IReadOnlyList<BenchmarkPairOutcome> pairs,
        BenchmarkCohort cohort) =>
        from family in cohort.Cases.Select(entry => entry.Family).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
        from arm in cohort.Arms.Order()
        let within = pairs.Where(pair => pair.Family == family && pair.Complete).ToArray()
        select new BenchmarkFamilyTotals(family, arm, within.Length,
            within.Count(pair => pair.Slots.Any(slot => slot.Arm == arm && slot.Outcome == BenchmarkOutcome.Pass)));
}
