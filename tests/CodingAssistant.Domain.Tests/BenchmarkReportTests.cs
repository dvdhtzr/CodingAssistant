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
        Sha256Hex.Of("model").Value, 2, 40, 1_800, 600_000, 3, [Grounded, Suppressed],
        [.. new[] { ("C1", "change"), ("C2", "application") }.Select(entry => new BenchmarkCase(entry.Item1,
            entry.Item2, $"Case {entry.Item1}", Sha256Hex.Of(entry.Item1).Value,
            [
                new BenchmarkCriterion("works", "It does what the case asks.", BenchmarkTier.Behavioral,
                    VerifierId: judgeable ? Verifier : null),
            ]))]);

    private static BenchmarkParameters Parameters() =>
        new(Sha256Hex.Of("runtime").Value, 0, 900, 11, 8_192, 7, true);

    /// <summary>A preflight that allows these trials: the owner's phrase over this cohort and order.</summary>
    private static BenchmarkReadiness Allowed(BenchmarkCohort cohort, BenchmarkPlan plan)
    {
        var read = new DateTimeOffset(2026, 12, 24, 18, 0, 0, TimeSpan.Zero);
        var preflight = new BenchmarkPreflight(HexId.New(), BenchmarkEvidenceKind.ActualModel,
            new BenchmarkHost("10.0.100", "22.11.0", "0.5.4", "AMD Ryzen 9 7950X", 32, 65_536, true,
                cohort.ModelDigest), cohort.Digest(), cohort.Revision, BenchmarkPreflight.Order(plan),
            cohort.InferenceCallCeiling, cohort.ElapsedSecondsCeiling, cohort.TokenCeiling,
            cohort.RepairAttemptCeiling, true, false, true, read);
        return preflight.Readiness(cohort, plan, new BenchmarkAuthorization(HexId.New(), cohort.Digest(),
            BenchmarkPreflight.Order(plan), cohort.ModelDigest, read.AddHours(-1)));
    }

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

        // These trials recorded neither figure, so the report names both as unavailable rather than
        // stating a median over the trials that happened to report.
        Assert.Equal([BenchmarkReport.Tokens, BenchmarkReport.RepairAttempts], report.UnavailableFigures);
        Assert.All(report.Medians, entry =>
        {
            Assert.Null(entry.Tokens);
            Assert.Null(entry.RepairAttempts);
        });
    }

    [Fact]
    public void A_baseline_whose_trials_recorded_everything_states_every_figure_and_earns_the_marker()
    {
        var (cohort, plan, runs, evidence) = Trials();
        var recorded = runs.Select(run => run with
        {
            PromptTokens = run.Arm == Grounded ? 6_000 : 3_000,
            CompletionTokens = 900,
            RepairAttempts = run.Arm == Grounded ? 0 : 1,
        }).ToList();

        var report = BenchmarkReport.Compose(cohort, plan, recorded, evidence,
            BenchmarkEvidenceKind.ActualModel, HexId.New());

        Assert.Empty(report.UnavailableFigures);
        Assert.Equal(6_900, report.Medians.Single(entry => entry.Arm == Grounded).Tokens);
        Assert.Equal(3_900, report.Medians.Single(entry => entry.Arm == Suppressed).Tokens);
        Assert.Equal(0, report.Medians.Single(entry => entry.Arm == Grounded).RepairAttempts);
        Assert.Equal(4, report.Rollup.Arms.Single(entry => entry.Arm == Suppressed).RepairAttempts);
        Assert.Equal(27_600, report.Rollup.Arms.Single(entry => entry.Arm == Grounded).Tokens);

        // Grounding cost more than twice the tokens here and needed no repair, which is the shape of
        // trade-off the charter asks to be reported beside the outcome rather than under it.
        var reproduction = BenchmarkReport.Compose(cohort, plan, recorded, evidence,
            BenchmarkEvidenceKind.ActualModel, HexId.New());
        var locked = new BenchmarkPreregistration(HexId.New(), report.Digest(), report.Rollup.CohortSha256,
            report.Rollup.PlanSha256, BenchmarkMetric.PairedPassRatePercentagePoints, 20, true,
            new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));

        // And with every requirement met the rule says so: it is a hard rule, not an unsatisfiable one.
        var state = BenchmarkMarker.Evaluate(cohort, report, reproduction, locked, Allowed(cohort, plan));
        Assert.True(state.Earned);
        Assert.Empty(state.Unmet);
    }

    [Fact]
    public void One_trial_that_did_not_record_a_figure_makes_the_figure_absent_and_not_a_partial_total()
    {
        var (cohort, plan, runs, evidence) = Trials();
        var recorded = runs.Select(run => run with
        {
            PromptTokens = run.Order == 1 ? null : 6_000,
            CompletionTokens = run.Order == 1 ? null : 900,
            RepairAttempts = 0,
        }).ToList();
        var arm = plan.Trials.Single(trial => trial.Order == 1).Arm;

        var report = BenchmarkReport.Compose(cohort, plan, recorded, evidence,
            BenchmarkEvidenceKind.ActualModel, HexId.New());

        // The arm that holds the silent trial reports no token total and no token median at all. The
        // other arm still reports its own, because it measured every one of its trials.
        Assert.Null(report.Rollup.Arms.Single(entry => entry.Arm == arm).Tokens);
        Assert.Null(report.Medians.Single(entry => entry.Arm == arm).Tokens);
        Assert.NotNull(report.Medians.Single(entry => entry.Arm != arm).Tokens);

        // So tokens are unavailable for this report and repair attempts are not: each figure stands or
        // falls on its own.
        Assert.Equal([BenchmarkReport.Tokens], report.UnavailableFigures);
        Assert.Contains(BenchmarkMarker.Unmeasured,
            BenchmarkMarker.Evaluate(cohort, report, report, null, Allowed(cohort, plan)).Unmet);
    }

    [Theory]
    [InlineData(600_001, 0, true)]
    [InlineData(600_000, 0, false)]
    [InlineData(1_000, 4, true)]
    [InlineData(1_000, 3, false)]
    public void A_trial_over_a_declared_ceiling_was_not_run_under_the_protocol(int tokens, int repairs,
        bool refused)
    {
        var (cohort, plan, runs, evidence) = Trials();
        var run = runs[0] with { PromptTokens = tokens, CompletionTokens = 0, RepairAttempts = repairs };

        var score = BenchmarkScoring.Score(cohort, run,
            [.. evidence.Where(row => row.ProjectId == run.ProjectId)]);

        Assert.Equal(refused, score.Outcome == BenchmarkOutcome.ProtocolError);
    }

    [Fact]
    public void A_total_over_rounds_that_did_not_all_report_is_not_a_total()
    {
        // Every round reported: a sum, and repair attempts recorded as none is zero, not absent.
        var measured = BenchmarkEffort.Of(2, 60, [(1_000, 200), (1_500, 300)], 0);
        Assert.Equal(2_500, measured.PromptTokens);
        Assert.Equal(3_000, measured.Tokens);
        Assert.Equal(0, measured.RepairAttempts);

        // One round silent, and the trial's token total is absent rather than a sum of the rest.
        var partial = BenchmarkEffort.Of(2, 60, [(1_000, 200), (null, null)], 1);
        Assert.Null(partial.PromptTokens);
        Assert.Null(partial.Tokens);
        Assert.Equal(1, partial.RepairAttempts);

        // No rounds at all is not a token count of zero, and an unread attempt count is not zero either.
        Assert.Null(BenchmarkEffort.Of(0, 60, [], null).Tokens);
        Assert.Null(BenchmarkEffort.Of(1, 60, [(10, 10)], null).RepairAttempts);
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
        var (cohort, plan, _, _) = Trials();
        var complete = BenchmarkMarker.Evaluate(Cohort(), baseline, reproduction, locked,
            Allowed(cohort, plan));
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
