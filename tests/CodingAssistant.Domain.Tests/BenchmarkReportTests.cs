using CodingAssistant.Domain;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

/// <summary>
/// The baseline report and the target locked against it: that the report states its denominators and
/// what it could not measure, that a second recomputation of the same trials agrees with it, and that
/// a target cannot be set against a baseline it does not name or switched once a result is in.
/// </summary>
public sealed class BenchmarkReportTests
{
    private const string Verifier = "chromium-trusted-evaluator";
    private const BenchmarkArm Grounded = BenchmarkArm.DocumentationGrounded;
    private const BenchmarkArm Suppressed = BenchmarkArm.DocumentationSuppressed;

    private static BenchmarkCohort Cohort(bool judgeable = true) => new("paired", 1,
        Sha256Hex.Of("model").Value, 2, 40, 1_800, [Grounded, Suppressed],
        [.. new[] { ("C1", "change"), ("C2", "application") }.Select(entry => new BenchmarkCase(entry.Item1,
            entry.Item2, $"Case {entry.Item1}", Sha256Hex.Of(entry.Item1).Value,
            [
                new BenchmarkCriterion("works", "It does what the case asks.", BenchmarkTier.Behavioral,
                    VerifierId: judgeable ? Verifier : null),
            ]))]);

    private static BenchmarkParameters Parameters() =>
        new(Sha256Hex.Of("runtime").Value, 0, 900, 11, 8_192, 7, true);

    /// <summary>Grounding passes, suppression fails, one trial takes longer than the others.</summary>
    private static (BenchmarkCohort Cohort, BenchmarkPlan Plan, List<BenchmarkRun> Runs,
        List<BenchmarkEvidence> Evidence) Trials(bool judgeable = true)
    {
        var cohort = Cohort(judgeable);
        var plan = BenchmarkPlan.Create(cohort, Parameters());
        var runs = new List<BenchmarkRun>();
        var evidence = new List<BenchmarkEvidence>();
        foreach (var slot in plan.Trials)
        {
            var run = new BenchmarkRun(HexId.New(), plan.CohortSha256, plan.Revision, slot.CaseId, slot.Arm,
                slot.Repeat, slot.Order, cohort.ModelDigest, Sha256Hex.Of($"artifact-{slot.Order}").Value,
                HexId.New(), slot.Arm == Grounded ? 20 : 10, slot.Arm == Grounded ? 300 : 120);
            runs.Add(run);
            evidence.Add(new BenchmarkEvidence(run.CaseId, "works", cohort.Digest(), cohort.Revision,
                run.ArtifactSha256, run.ProjectId, Verifier, Sha256Hex.Of("evaluator").Value,
                BenchmarkTier.Behavioral, true, HexId.New(),
                slot.Arm == Grounded ? BenchmarkOutcome.Pass : BenchmarkOutcome.Fail, DateTimeOffset.UtcNow));
        }

        return (cohort, plan, runs, evidence);
    }

    private static BenchmarkReport Report(BenchmarkEvidenceKind kind = BenchmarkEvidenceKind.ActualModel,
        bool judgeable = true)
    {
        var (cohort, plan, runs, evidence) = Trials(judgeable);
        return BenchmarkReport.Compose(cohort, plan, runs, evidence, kind, HexId.New());
    }

    [Fact]
    public void The_report_states_its_categories_medians_and_what_it_did_not_measure()
    {
        var report = Report();

        Assert.Equal(4, report.Rollup.PairsComplete);
        Assert.Equal(100m, report.Rollup.DifferencePercentagePoints(Suppressed, Grounded));

        // Failures are categorized by the scorer's own words, never summarized into a rate.
        var failure = Assert.Single(report.Failures);
        Assert.Equal(Suppressed, failure.Arm);
        Assert.Equal(BenchmarkScoring.NotPassed, failure.Reason);
        Assert.Equal(4, failure.Trials);

        // Medians are medians, and each says how many trials it was taken over.
        Assert.Equal(300, report.Medians.Single(entry => entry.Arm == Grounded).ElapsedSeconds);
        Assert.Equal(10, report.Medians.Single(entry => entry.Arm == Suppressed).InferenceCalls);
        Assert.All(report.Medians, entry => Assert.Equal(4, entry.Trials));

        // And the figures this harness cannot produce are in the report, not missing from it.
        Assert.Equal(["tokens", "repair attempts"], report.UnavailableFigures);
    }

    [Fact]
    public void A_second_recomputation_of_the_same_trials_agrees_and_a_changed_one_does_not()
    {
        var (cohort, plan, runs, evidence) = Trials();
        var first = BenchmarkReport.Compose(cohort, plan, runs, evidence, BenchmarkEvidenceKind.ActualModel,
            HexId.New());
        var again = BenchmarkReport.Compose(cohort, plan, runs, evidence, BenchmarkEvidenceKind.ActualModel,
            HexId.New());

        Assert.True(first.Reproduces(again));
        Assert.NotEqual(first.ReportId, again.ReportId);

        // A report of the same trials called model-free is a different claim, not a reproduction.
        Assert.False(first.Reproduces(BenchmarkReport.Compose(cohort, plan, runs, evidence,
            BenchmarkEvidenceKind.ModelFree, HexId.New())));

        // And one trial's evidence turned round is a different result, which cannot pass as the same one.
        var altered = evidence.Select(row => row.CaseId == "C1" && row.Outcome == BenchmarkOutcome.Fail
            ? row with { Outcome = BenchmarkOutcome.Pass }
            : row).ToList();
        Assert.False(first.Reproduces(BenchmarkReport.Compose(cohort, plan, runs, altered,
            BenchmarkEvidenceKind.ActualModel, HexId.New())));
    }

    [Fact]
    public void A_target_is_locked_against_one_baseline_and_cannot_be_switched_afterwards()
    {
        var baseline = Report();
        var locked = new BenchmarkPreregistration(HexId.New(), baseline.Digest(), baseline.Rollup.CohortSha256,
            baseline.Rollup.PlanSha256, BenchmarkMetric.PairedPassRatePercentagePoints, 20, true,
            new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(locked, locked.Lock(baseline, existing: null));

        // Below the charter's floor, or with the holdout already looked at, is not a lock.
        Assert.All(new[]
        {
            locked with { Threshold = 19 },
            locked with { Metric = BenchmarkMetric.RelativeFailureReductionPercent, Threshold = 29 },
            locked with { HoldoutUntouched = false },
            locked with { LockedUtc = default },
        }, candidate => Assert.Throws<DomainException>(() => candidate.Lock(baseline, existing: null)));

        // It must name this baseline: a target set against another report, or against none, is refused.
        Assert.Throws<DomainException>(() =>
            (locked with { BaselineReportSha256 = Sha256Hex.Of("another report").Value }).Lock(baseline, null));

        // Once locked, the figure cannot change and the threshold cannot be lowered.
        Assert.Throws<DomainException>(() => (locked with
        {
            PreregistrationId = HexId.New(),
            Metric = BenchmarkMetric.RelativeFailureReductionPercent,
            Threshold = 30,
        }).Lock(baseline, locked));
        Assert.Throws<DomainException>(() => (locked with
        {
            PreregistrationId = HexId.New(),
            Threshold = 20,
        }).Lock(baseline, locked with { Threshold = 25 }));

        // Raising it, later, is allowed: it makes the target harder, not the result easier.
        _ = (locked with { PreregistrationId = HexId.New(), Threshold = 25, LockedUtc = locked.LockedUtc })
            .Lock(baseline, locked);
    }

    [Fact]
    public void The_marker_names_everything_standing_in_its_way()
    {
        var baseline = Report();
        var reproduction = Report();
        var locked = new BenchmarkPreregistration(HexId.New(), baseline.Digest(), baseline.Rollup.CohortSha256,
            baseline.Rollup.PlanSha256, BenchmarkMetric.PairedPassRatePercentagePoints, 20, true,
            new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));

        // Even this, a clean paired baseline on the pinned model, is not enough: tokens and repair
        // attempts are not measured, and the marker says so instead of rounding up to earned.
        var complete = BenchmarkMarker.Evaluate(Cohort(), baseline, reproduction, locked);
        Assert.False(complete.Earned);
        Assert.Equal([BenchmarkMarker.Unmeasured], complete.Unmet);
        Assert.Equal("AEI1_BENCHMARK_BASELINE_PASS", complete.Marker);

        // With nothing run at all, it says that, and the unjudgeable criteria beside it.
        var nothing = BenchmarkMarker.Evaluate(Cohort(judgeable: false), null, null, null);
        Assert.Equal([BenchmarkMarker.NoTrials, BenchmarkMarker.Unjudgeable], nothing.Unmet);

        // A sandbox stands in for nothing, and an unreproduced, unpreregistered report earns nothing.
        var sandbox = BenchmarkMarker.Evaluate(Cohort(), Report(BenchmarkEvidenceKind.Sandbox), null, null);
        Assert.Contains(BenchmarkMarker.NotActualModel, sandbox.Unmet);
        Assert.Contains(BenchmarkMarker.NotReproduced, sandbox.Unmet);
        Assert.Contains(BenchmarkMarker.NotPreregistered, sandbox.Unmet);
    }
}
