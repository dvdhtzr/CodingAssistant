using CodingAssistant.Domain;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

/// <summary>
/// The paired plan: that it covers the cohort exactly, that it is the same plan every time it is
/// derived, that which arm leads is not a constant, and that a plan which could not have come from the
/// cohort is refused rather than run.
/// </summary>
public sealed class BenchmarkPlanTests
{
    private const string Verifier = "chromium-trusted-evaluator";

    private static BenchmarkCohort Cohort(int cases = 4, int repeats = 3) => new("paired", 1,
        Sha256Hex.Of("model").Value, repeats, 40, 1_800, 600_000, 3,
        [BenchmarkArm.DocumentationGrounded, BenchmarkArm.DocumentationSuppressed],
        [.. Enumerable.Range(1, cases).Select(index => new BenchmarkCase($"C{index}",
            index % 2 == 0 ? "application" : "change", $"Case {index}", Sha256Hex.Of($"case{index}").Value,
            [
                new BenchmarkCriterion("works", "It does what the case asks.", BenchmarkTier.Behavioral,
                    VerifierId: Verifier),
                new BenchmarkCriterion("isolation", "It reaches no network.", BenchmarkTier.SourceOnly,
                    Protected: true, VerifierId: Verifier),
            ]))]);

    private static BenchmarkParameters Parameters(int orderSeed = 7) =>
        new(Sha256Hex.Of("runtime").Value, 0, 900, 11, 8_192, orderSeed, true);

    [Fact]
    public void The_plan_runs_every_case_the_same_number_of_times_in_both_arms()
    {
        var cohort = Cohort();
        var plan = BenchmarkPlan.Create(cohort, Parameters());

        Assert.Equal(cohort.Cases.Count * cohort.Repeats * 2, plan.Trials.Count);
        Assert.Equal([.. Enumerable.Range(1, plan.Trials.Count)], [.. plan.Trials.Select(trial => trial.Order)]);
        Assert.All(cohort.Cases, entry => Assert.All(cohort.Arms, arm =>
            Assert.Equal(cohort.Repeats,
                plan.Trials.Count(trial => trial.CaseId == entry.CaseId && trial.Arm == arm))));

        // Each pair is two trials of one case and repeat, in both arms, next to each other in the order.
        Assert.All(plan.Trials.GroupBy(trial => trial.PairId, StringComparer.Ordinal), pair =>
        {
            var slots = pair.OrderBy(trial => trial.Order).ToArray();
            Assert.Equal(2, slots.Length);
            Assert.Equal(slots[0].CaseId, slots[1].CaseId);
            Assert.Equal(slots[0].Repeat, slots[1].Repeat);
            Assert.NotEqual(slots[0].Arm, slots[1].Arm);
            Assert.Equal(1, slots[1].Order - slots[0].Order);
        });
    }

    [Fact]
    public void The_same_cohort_and_parameters_give_the_same_order_and_a_different_seed_does_not()
    {
        var cohort = Cohort();
        var first = BenchmarkPlan.Create(cohort, Parameters());
        var again = BenchmarkPlan.Create(cohort, Parameters());
        var other = BenchmarkPlan.Create(cohort, Parameters(orderSeed: 8));

        // The plan identity differs because each is a distinct plan record; the order does not.
        Assert.Equal(first.Digest(), again.Digest());
        Assert.NotEqual(first.PlanId, again.PlanId);
        Assert.NotEqual(first.Digest(), other.Digest());

        // And a reseeded plan is the same work in another order, not different work.
        Assert.Equal(
            first.Trials.Select(trial => (trial.CaseId, trial.Repeat, trial.Arm)).OrderBy(trial => trial.ToString()),
            other.Trials.Select(trial => (trial.CaseId, trial.Repeat, trial.Arm)).OrderBy(trial => trial.ToString()));
    }

    [Fact]
    public void Which_arm_leads_alternates_instead_of_being_whichever_was_written_first()
    {
        var plan = BenchmarkPlan.Create(Cohort(cases: 8), Parameters());
        var leaders = plan.Trials
            .GroupBy(trial => trial.PairId, StringComparer.Ordinal)
            .Select(pair => pair.OrderBy(trial => trial.Order).First().Arm)
            .ToArray();

        Assert.Equal(24, leaders.Length);
        Assert.Contains(BenchmarkArm.DocumentationGrounded, leaders);
        Assert.Contains(BenchmarkArm.DocumentationSuppressed, leaders);
    }

    [Fact]
    public void A_plan_that_could_not_have_come_from_the_cohort_is_refused()
    {
        var cohort = Cohort();
        var plan = BenchmarkPlan.Create(cohort, Parameters());
        var slots = plan.Trials;

        var refused = new[]
        {
            // An arm swapped, so one pair compares an arm with itself.
            plan with { Trials = [.. slots.Select(trial => trial.Order == 1 ? trial with { Arm = slots[1].Arm } : trial)] },
            // A pair pulled apart in the order, so the two halves no longer run under like conditions.
            plan with { Trials = [.. slots.Select(trial => trial.Order switch
            {
                2 => trial with { Order = slots.Count },
                var last when last == slots.Count => trial with { Order = 2 },
                _ => trial,
            })] },
            // An order used twice.
            plan with { Trials = [.. slots.Select(trial => trial.Order == 2 ? trial with { Order = 1 } : trial)] },
            // A trial dropped, so a case is run more often in one arm than the other.
            plan with { Trials = [.. slots.Where(trial => trial.Order != slots.Count)] },
            // A repeat the cohort never declared.
            plan with { Trials = [.. slots.Select(trial => trial.Order == 1 ? trial with { Repeat = 99 } : trial)] },
            // A pair renamed, so it no longer says which case and repeat it is.
            plan with { Trials = [.. slots.Select(trial => trial with { PairId = "anything" })] },
            // The cohort's own digest moved on underneath it.
            plan with { Revision = 2 },
        };

        Assert.All(refused, candidate =>
            Assert.Throws<DomainException>(() => candidate.Require(cohort)));
    }

    [Fact]
    public void A_parameter_set_that_does_not_reset_or_does_not_hold_still_is_refused()
    {
        var cohort = Cohort();

        Assert.All(new[]
        {
            Parameters() with { ResetProjectBetweenTrials = false },
            Parameters() with { TemperatureMilli = -1 },
            Parameters() with { TemperatureMilli = 2_001 },
            Parameters() with { TopPMilli = 0 },
            Parameters() with { ContextTokens = 1_023 },
            Parameters() with { RuntimeDigest = "not a digest" },
        }, parameters => Assert.Throws<DomainException>(() => BenchmarkPlan.Create(cohort, parameters)));

        // A paired plan needs exactly two arms: one arm pairs with nothing, three is three plans.
        Assert.All(new[]
        {
            cohort with { Arms = [BenchmarkArm.Baseline] },
            cohort with { Arms = [BenchmarkArm.Baseline, BenchmarkArm.Harness, BenchmarkArm.HarnessExtended] },
        }, candidate => Assert.Throws<DomainException>(() => BenchmarkPlan.Create(candidate, Parameters())));
    }

    [Fact]
    public void The_plan_names_the_one_parameter_set_both_arms_run_under()
    {
        var plan = BenchmarkPlan.Create(Cohort(), Parameters());

        // There is one parameter set on the plan and no per-arm override anywhere in it, so the arms
        // cannot differ in temperature, context or seed however the trials are ordered.
        Assert.Equal(0, plan.Parameters.TemperatureMilli);
        Assert.True(plan.Parameters.ResetProjectBetweenTrials);
        Assert.DoesNotContain(plan.Digest(), plan.Trials.Select(trial => trial.PairId));
        Assert.Equal(plan.Digest(), (plan with { PlanId = HexId.New() }).Digest());
    }
}
