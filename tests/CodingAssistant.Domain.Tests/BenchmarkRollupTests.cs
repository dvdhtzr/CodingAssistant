using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

/// <summary>
/// The paired readback: every slot accounted for, every run that belongs in no slot refused by name,
/// and no rate stated on a denominator it was not taken over.
/// </summary>
public sealed class BenchmarkRollupTests
{
    private const string Verifier = "chromium-trusted-evaluator";
    private const BenchmarkArm Grounded = BenchmarkArm.DocumentationGrounded;
    private const BenchmarkArm Suppressed = BenchmarkArm.DocumentationSuppressed;

    private static BenchmarkCohort Cohort() => new("paired", 1, Sha256Hex.Of("model").Value, 2, 40, 1_800, 600_000, 3,
        [Grounded, Suppressed],
        [.. new[] { ("C1", "change"), ("C2", "application") }.Select(entry => new BenchmarkCase(entry.Item1,
            entry.Item2, $"Case {entry.Item1}", Sha256Hex.Of(entry.Item1).Value,
            [
                new BenchmarkCriterion("works", "It does what the case asks.", BenchmarkTier.Behavioral,
                    VerifierId: Verifier),
            ]))]);

    private static BenchmarkParameters Parameters() =>
        new(Sha256Hex.Of("runtime").Value, 0, 900, 11, 8_192, 7, true);

    /// <summary>A run for one slot, with its own project and artifact, as a reset between trials gives.</summary>
    private static BenchmarkRun Run(BenchmarkCohort cohort, BenchmarkPlan plan, BenchmarkTrialSlot slot,
        int inferenceCalls = 10, int elapsedSeconds = 60, BenchmarkOutcome? terminal = null) =>
        new(HexId.New(), plan.CohortSha256, plan.Revision, slot.CaseId, slot.Arm, slot.Repeat, slot.Order,
            cohort.ModelDigest, Sha256Hex.Of($"artifact-{slot.Order}").Value, HexId.New(), inferenceCalls,
            elapsedSeconds, terminal);

    private static BenchmarkEvidence Evidence(BenchmarkCohort cohort, BenchmarkRun run, BenchmarkOutcome outcome) =>
        new(run.CaseId, "works", cohort.Digest(), cohort.Revision, run.ArtifactSha256, run.ProjectId, Verifier,
            Sha256Hex.Of("evaluator").Value, BenchmarkTier.Behavioral, true, HexId.New(), outcome,
            DateTimeOffset.UtcNow);

    /// <summary>Grounding passes every case here and suppression fails them: a clean, complete readback.</summary>
    private static (BenchmarkCohort Cohort, BenchmarkPlan Plan, List<BenchmarkRun> Runs,
        List<BenchmarkEvidence> Evidence) Trials()
    {
        var cohort = Cohort();
        var plan = BenchmarkPlan.Create(cohort, Parameters());
        var runs = new List<BenchmarkRun>();
        var evidence = new List<BenchmarkEvidence>();
        foreach (var slot in plan.Trials)
        {
            var run = Run(cohort, plan, slot);
            runs.Add(run);
            evidence.Add(Evidence(cohort, run,
                slot.Arm == Grounded ? BenchmarkOutcome.Pass : BenchmarkOutcome.Fail));
        }

        return (cohort, plan, runs, evidence);
    }

    [Fact]
    public void A_complete_readback_states_the_difference_with_the_pairs_it_was_taken_over()
    {
        var (cohort, plan, runs, evidence) = Trials();

        var rollup = BenchmarkPairing.Rollup(cohort, plan, runs, evidence);

        Assert.Empty(rollup.Refusals);
        Assert.Equal(4, rollup.Pairs.Count);
        Assert.Equal(4, rollup.PairsComplete);
        Assert.Equal(0, rollup.PairsIncomplete);
        Assert.All(rollup.Pairs, pair => Assert.True(pair.Discordant));
        Assert.Equal(100m, rollup.DifferencePercentagePoints(Suppressed, Grounded));
        Assert.Equal(-100m, rollup.DifferencePercentagePoints(Grounded, Suppressed));
        Assert.Null(rollup.DifferencePercentagePoints(Grounded, Grounded));
        Assert.Null(rollup.DifferencePercentagePoints(Grounded, BenchmarkArm.Baseline));

        // Both families are reported, so a difference cannot be shown without where it came from.
        Assert.Equal(["application", "application", "change", "change"],
            rollup.Families.Select(family => family.Family));
        Assert.All(rollup.Families.Where(family => family.Arm == Grounded),
            family => Assert.Equal(family.Complete, family.Pass));
        Assert.All(rollup.Families.Where(family => family.Arm == Suppressed), family => Assert.Equal(0, family.Pass));
    }

    [Fact]
    public void The_effort_ledger_is_counts_and_seconds_for_each_arm()
    {
        var (cohort, plan, runs, evidence) = Trials();
        runs = [.. runs.Select(run => run.Arm == Grounded
            ? run with { InferenceCalls = 20, ElapsedSeconds = 300 }
            : run)];

        var rollup = BenchmarkPairing.Rollup(cohort, plan, runs, evidence);
        var grounded = rollup.Arms.Single(totals => totals.Arm == Grounded);
        var suppressed = rollup.Arms.Single(totals => totals.Arm == Suppressed);

        Assert.Equal(4, grounded.Attempted);
        Assert.Equal(4, grounded.Pass);
        Assert.Equal(80, grounded.InferenceCalls);
        Assert.Equal(1_200, grounded.ElapsedSeconds);
        Assert.Equal(4, suppressed.Fail);
        Assert.Equal(40, suppressed.InferenceCalls);
        Assert.Equal(240, suppressed.ElapsedSeconds);

        // Grounding cost more here, which the readback states beside the difference rather than under it.
        Assert.True(grounded.InferenceCalls > suppressed.InferenceCalls);
    }

    [Fact]
    public void A_trial_that_never_ran_leaves_its_pair_incomplete_and_still_in_the_denominator()
    {
        var (cohort, plan, runs, evidence) = Trials();
        var dropped = plan.Trials.Single(trial => trial.Order == 1);

        var rollup = BenchmarkPairing.Rollup(cohort, plan,
            [.. runs.Where(run => run.Order != dropped.Order)], evidence);

        Assert.Equal(4, rollup.Pairs.Count);
        Assert.Equal(3, rollup.PairsComplete);
        Assert.Equal(1, rollup.PairsIncomplete);
        var pair = Assert.Single(rollup.Pairs, entry => !entry.Complete);
        Assert.Equal(BenchmarkPairing.NoRun,
            Assert.Single(pair.Slots, slot => slot.Outcome is null).Reason);
        Assert.False(pair.Discordant);
        Assert.Equal(1, rollup.Arms.Single(totals => totals.Arm == dropped.Arm).Missing);

        // The attempt that did happen is still in its arm's totals, and the comparison is over three.
        Assert.Equal(4, rollup.Arms.Single(totals => totals.Arm == dropped.Arm).Attempted);
        Assert.Equal(100m, rollup.DifferencePercentagePoints(Suppressed, Grounded));
    }

    [Theory]
    [InlineData("repeated")]
    [InlineData("shared-project")]
    [InlineData("outside")]
    [InlineData("other-cohort")]
    public void A_run_that_cannot_be_placed_in_exactly_one_slot_is_refused_by_name(string fault)
    {
        var (cohort, plan, runs, evidence) = Trials();
        var first = runs[0];
        var expected = fault switch
        {
            "repeated" => BenchmarkPairing.Repeated,
            "shared-project" => BenchmarkPairing.SharedProject,
            "outside" => BenchmarkPairing.Outside,
            _ => BenchmarkPairing.OtherPlan,
        };

        if (fault == "shared-project")
        {
            // Another slot's trial, run in the project the first one used, so no reset is proven.
            var other = plan.Trials[2];
            runs.RemoveAll(run => run.Order == other.Order);
            runs.Add(Run(cohort, plan, other) with { ProjectId = first.ProjectId });
        }
        else
        {
            runs.Add(fault switch
            {
                // A second run claiming the same slot: the readback will not choose between them.
                "repeated" => first with { RunId = HexId.New() },
                // A trial at an order the plan does not have.
                "outside" => first with { RunId = HexId.New(), Order = 99 },
                _ => first with { RunId = HexId.New(), Revision = 2 },
            });
        }

        var rollup = BenchmarkPairing.Rollup(cohort, plan, runs, evidence);

        Assert.Contains(expected, rollup.Refusals);
        if (fault is "repeated" or "shared-project")
        {
            // The slots involved are voided rather than resolved in somebody's favour.
            Assert.True(rollup.PairsIncomplete >= 1);
            Assert.Contains(rollup.Pairs.SelectMany(pair => pair.Slots),
                slot => slot.Outcome is null && slot.Reason == BenchmarkPairing.NoRun);
        }
        else
        {
            Assert.Equal(4, rollup.PairsComplete);
        }
    }

    [Fact]
    public void A_trial_that_timed_out_keeps_that_outcome_and_is_not_a_failure()
    {
        var (cohort, plan, runs, evidence) = Trials();
        runs = [.. runs.Select(run => run.Order == 1 ? run with { Terminal = BenchmarkOutcome.Timeout } : run)];

        var rollup = BenchmarkPairing.Rollup(cohort, plan, runs, evidence);
        var arm = plan.Trials.Single(trial => trial.Order == 1).Arm;
        var totals = rollup.Arms.Single(entry => entry.Arm == arm);

        Assert.Equal(1, totals.Timeout);
        Assert.Equal(4, totals.Attempted);
        Assert.Equal(0, totals.Missing);
        Assert.Equal(4, rollup.PairsComplete);

        // It reached judgement in neither arm's favour: the pair is complete and not discordant.
        var pair = rollup.Pairs.Single(entry =>
            entry.Slots.Any(slot => slot.Outcome == BenchmarkOutcome.Timeout));
        Assert.False(pair.Discordant);
    }

    [Fact]
    public void The_readback_carries_counts_and_identifiers_and_nothing_a_run_produced()
    {
        var secret = "the expected total is 15 and the seeded defect is the off-by-one on line 12";
        var cohort = Cohort();
        var titled = cohort with
        {
            Cases = [.. cohort.Cases.Select(entry => entry with
            {
                Title = secret,
                Criteria = [.. entry.Criteria.Select(criterion => criterion with { Statement = secret })],
            })],
        };
        var plan = BenchmarkPlan.Create(titled, Parameters());
        var runs = plan.Trials.Select(slot => Run(titled, plan, slot)).ToArray();
        var evidence = runs.Select(run => Evidence(titled, run, BenchmarkOutcome.Pass)).ToArray();

        var rollup = BenchmarkPairing.Rollup(titled, plan, runs, evidence);
        var written = System.Text.Json.JsonSerializer.Serialize(rollup);

        // A report of this is shown to people and may be shown to a model. Nothing a case holds back
        // travels in it: not a title, not a criterion statement, not a word of what the case expects.
        Assert.DoesNotContain(secret, written, StringComparison.Ordinal);
        Assert.DoesNotContain("off-by-one", written, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("C1-r1", written, StringComparison.Ordinal);
    }
}
