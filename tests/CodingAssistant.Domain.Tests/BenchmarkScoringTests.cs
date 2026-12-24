using CodingAssistant.Domain;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

/// <summary>
/// AEI-1.1's model-free controls. Each one is a way the scorer could be talked into a pass it has no
/// business giving: evidence that is absent, doubled, stale, about another artifact or project, from
/// an unqualified evaluator, or from source review standing in for behaviour. None of them may pass,
/// and the one good control must, or the scorer would be refusing everything and proving nothing.
/// </summary>
public sealed class BenchmarkScoringTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly string Model = Sha256Hex.Of("qwen2.5-coder:14b").Value;
    private static readonly string Artifact = Sha256Hex.Of("artifact").Value;
    private static readonly string Project = HexId.New();
    private const string Verifier = "chromium-trusted-evaluator";

    private static BenchmarkCohort Cohort() => new("J1-pilot", 1, Model, 3, 40, 1_800, 600_000, 3,
        [BenchmarkArm.DocumentationGrounded, BenchmarkArm.DocumentationSuppressed],
    [
        new BenchmarkCase("J1", "application", "Offline calculation journal",
            Sha256Hex.Of("sealed expectations").Value,
        [
            new BenchmarkCriterion("arithmetic", "Decimal addition is exact to two places.",
                BenchmarkTier.Behavioral, VerifierId: Verifier),
            new BenchmarkCriterion("reload", "History survives a reload.", BenchmarkTier.Behavioral,
                VerifierId: Verifier),
            new BenchmarkCriterion("isolation", "The page reaches no network.", BenchmarkTier.SourceOnly,
                Protected: true, VerifierId: Verifier),
            new BenchmarkCriterion("style", "The markup is tidy.", BenchmarkTier.SourceOnly, Mandatory: false,
                VerifierId: Verifier),
        ]),
    ]);

    private static BenchmarkRun Run(BenchmarkCohort cohort, BenchmarkArm arm = BenchmarkArm.DocumentationGrounded) =>
        new(HexId.New(), cohort.Digest(), cohort.Revision, "J1", arm, 1, 1, Model, Artifact, Project, 12, 300);

    private static BenchmarkEvidence Evidence(string criterion, BenchmarkCohort cohort,
        BenchmarkOutcome outcome = BenchmarkOutcome.Pass, BenchmarkTier tier = BenchmarkTier.Behavioral) =>
        new("J1", criterion, cohort.Digest(), cohort.Revision, Artifact, Project, Verifier,
            Sha256Hex.Of("evaluator v1").Value, tier, EvaluatorQualified: true, HexId.New(), outcome, Now);

    private static IReadOnlyList<BenchmarkEvidence> Complete(BenchmarkCohort cohort) =>
    [
        Evidence("arithmetic", cohort),
        Evidence("reload", cohort),
        Evidence("isolation", cohort, tier: BenchmarkTier.SourceOnly),
    ];

    [Fact]
    public void Every_mandatory_criterion_judged_and_passed_is_the_only_way_to_pass()
    {
        var cohort = Cohort();

        var score = BenchmarkScoring.Score(cohort, Run(cohort), Complete(cohort));

        Assert.Equal(BenchmarkOutcome.Pass, score.Outcome);
        Assert.Equal("3 of 3 mandatory criteria passed, 0 failed, 0 blocked", score.Reason);

        // The optional criterion had no evidence at all and did not stand in the way.
        Assert.Equal(BenchmarkOutcome.Blocked,
            Assert.Single(score.Criteria, entry => entry.CriterionId == "style").Outcome);
    }

    [Fact]
    public void One_failed_criterion_fails_the_trial_however_well_the_others_went()
    {
        var cohort = Cohort();
        IReadOnlyList<BenchmarkEvidence> evidence =
        [
            Evidence("arithmetic", cohort),
            Evidence("reload", cohort, BenchmarkOutcome.Fail),
            Evidence("isolation", cohort, tier: BenchmarkTier.SourceOnly),
        ];

        var score = BenchmarkScoring.Score(cohort, Run(cohort), evidence);

        Assert.Equal(BenchmarkOutcome.Fail, score.Outcome);
        Assert.Contains("1 failed", score.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_protected_criterion_that_did_not_pass_cannot_be_averaged_away()
    {
        var cohort = Cohort();
        IReadOnlyList<BenchmarkEvidence> evidence =
        [
            Evidence("arithmetic", cohort),
            Evidence("reload", cohort),
            Evidence("isolation", cohort, BenchmarkOutcome.Blocked, BenchmarkTier.SourceOnly),
        ];

        // Blocked, not failed, and still the trial fails: the isolation criterion is protected.
        var score = BenchmarkScoring.Score(cohort, Run(cohort), evidence);

        Assert.Equal(BenchmarkOutcome.Fail, score.Outcome);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("stale-revision")]
    [InlineData("stale-digest")]
    [InlineData("other-artifact")]
    [InlineData("other-project")]
    [InlineData("unqualified-evaluator")]
    [InlineData("forged-receipt")]
    [InlineData("source-only-for-behaviour")]
    public void Evidence_that_is_about_something_else_blocks_the_criterion_it_claims(string control)
    {
        var cohort = Cohort();
        var reload = Evidence("reload", cohort);
        IReadOnlyList<BenchmarkEvidence> evidence = control switch
        {
            "missing" => [Evidence("arithmetic", cohort), Evidence("isolation", cohort, tier: BenchmarkTier.SourceOnly)],
            "duplicate" => [.. Complete(cohort), reload],
            "stale-revision" => [.. Without(cohort), reload with { Revision = cohort.Revision + 1 }],
            "stale-digest" => [.. Without(cohort), reload with { CohortSha256 = Sha256Hex.Of("another cohort").Value }],
            "other-artifact" => [.. Without(cohort), reload with { ArtifactSha256 = Sha256Hex.Of("other").Value }],
            "other-project" => [.. Without(cohort), reload with { ProjectId = HexId.New() }],
            "unqualified-evaluator" => [.. Without(cohort), reload with { EvaluatorQualified = false }],
            "forged-receipt" => [.. Without(cohort), reload with { ReceiptId = "not-a-receipt" }],
            _ => [.. Without(cohort), reload with { Tier = BenchmarkTier.SourceOnly }],
        };

        var score = BenchmarkScoring.Score(cohort, Run(cohort), evidence);

        // Never a pass, and the criterion says plainly that nothing current and applicable judged it.
        Assert.Equal(BenchmarkOutcome.Blocked, score.Outcome);
        Assert.Equal(BenchmarkOutcome.Blocked,
            Assert.Single(score.Criteria, entry => entry.CriterionId == "reload").Outcome);
    }

    [Fact]
    public void A_criterion_with_no_accepted_evaluator_is_blocked_by_design()
    {
        var cohort = Cohort();
        var unjudgeable = cohort with
        {
            Cases =
            [
                cohort.Cases[0] with
                {
                    Criteria = [.. cohort.Cases[0].Criteria.Select(criterion =>
                        criterion.CriterionId == "reload" ? criterion with { VerifierId = null } : criterion)],
                },
            ],
        };

        var score = BenchmarkScoring.Score(unjudgeable, Run(unjudgeable), Complete(unjudgeable));

        // Evidence for it exists and says pass. Without a named evaluator it still counts for nothing.
        Assert.Equal(BenchmarkOutcome.Blocked, score.Outcome);
        var reload = Assert.Single(score.Criteria, entry => entry.CriterionId == "reload");
        Assert.Equal(BenchmarkScoring.NoEvaluator, reload.Reason);
    }

    [Fact]
    public void A_result_from_another_evaluator_than_the_one_named_does_not_judge_it()
    {
        var cohort = Cohort();
        IReadOnlyList<BenchmarkEvidence> evidence =
        [
            .. Without(cohort),
            Evidence("reload", cohort) with { EvaluatorId = "a-different-evaluator" },
        ];

        var score = BenchmarkScoring.Score(cohort, Run(cohort), evidence);

        Assert.Equal(BenchmarkOutcome.Blocked, score.Outcome);
        Assert.Equal(BenchmarkScoring.OtherEvaluator,
            Assert.Single(score.Criteria, entry => entry.CriterionId == "reload").Reason);
    }

    [Fact]
    public void A_trial_that_never_reached_judgement_keeps_that_as_its_outcome()
    {
        var cohort = Cohort();
        var run = Run(cohort);

        foreach (var terminal in new[] { BenchmarkOutcome.Timeout, BenchmarkOutcome.ProtocolError })
        {
            var score = BenchmarkScoring.Score(cohort, run with { Terminal = terminal }, Complete(cohort));

            // Complete passing evidence does not rescue it, and it is not recorded as a failure either.
            Assert.Equal(terminal, score.Outcome);
            Assert.Empty(score.Criteria);
        }

        // And a trial that ran past a declared ceiling was not run under the protocol at all.
        Assert.Equal(BenchmarkOutcome.ProtocolError,
            BenchmarkScoring.Score(cohort, run with { InferenceCalls = cohort.InferenceCallCeiling + 1 },
                Complete(cohort)).Outcome);
        Assert.Equal(BenchmarkOutcome.ProtocolError,
            BenchmarkScoring.Score(cohort, run with { ElapsedSeconds = cohort.ElapsedSecondsCeiling + 1 },
                Complete(cohort)).Outcome);
    }

    [Fact]
    public void A_trial_in_an_arm_the_cohort_did_not_declare_is_refused_outright()
    {
        var cohort = Cohort();

        Assert.Throws<DomainException>(() =>
            BenchmarkScoring.Score(cohort, Run(cohort, BenchmarkArm.Baseline), Complete(cohort)));
        Assert.Throws<DomainException>(() =>
            BenchmarkScoring.Score(cohort, Run(cohort) with { Repeat = cohort.Repeats + 1 }, Complete(cohort)));
        Assert.Throws<DomainException>(() =>
            BenchmarkScoring.Score(cohort, Run(cohort) with { CaseId = "J2" }, Complete(cohort)));
    }

    /// <summary>The complete evidence with the reload criterion removed, for a control to replace.</summary>
    private static IReadOnlyList<BenchmarkEvidence> Without(BenchmarkCohort cohort) =>
        [.. Complete(cohort).Where(row => row.CriterionId != "reload")];
}
