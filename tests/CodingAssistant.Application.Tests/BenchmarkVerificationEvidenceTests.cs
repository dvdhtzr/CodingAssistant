using CodingAssistant.Application.Benchmark;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Tests;

/// <summary>
/// Turning an admitted verification job into criterion evidence: that a row exists only where a receipt
/// observed that criterion, that a job about another artifact or an uncontained guest yields nothing,
/// and that the evaluator is never recorded as qualified because a caller said so.
/// </summary>
public sealed class BenchmarkVerificationEvidenceTests
{
    private static readonly DateTimeOffset Recorded = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly string Artifact = Sha256Hex.Of("the produced page").Value;
    private static readonly string Evaluator = Sha256Hex.Of("the pinned evaluator image").Value;
    private static readonly string Project = HexId.New();

    private static BenchmarkCohort Cohort() => new("aei1-javascript", 2,
        Sha256Hex.Of("the pinned model").Value, 3, 40, 1800, 600_000, 3,
        [BenchmarkArm.DocumentationGrounded, BenchmarkArm.DocumentationSuppressed],
        [
            new BenchmarkCase("J1", "application", "Offline field-notes journal",
                Sha256Hex.Of("sealed").Value,
                [
                    new BenchmarkCriterion("isolation", "The page loads nothing remote.", BenchmarkTier.SourceOnly,
                        true, true, BenchmarkVerificationEvidence.AssetIntegrity),
                    new BenchmarkCriterion("syntax", "Every script parses.", BenchmarkTier.SourceOnly,
                        true, false, BenchmarkVerificationEvidence.JavaScriptSyntax),
                    new BenchmarkCriterion("arithmetic", "Hours total exactly.", BenchmarkTier.Behavioral,
                        true, false, BenchmarkVerificationEvidence.Chromium),
                    new BenchmarkCriterion("review", "A reviewer agrees.", BenchmarkTier.SourceOnly,
                        true, false, "source-review-structured.1"),
                ]),
        ]);

    private static BenchmarkRun Run(BenchmarkCohort cohort) => new(HexId.New(), cohort.Digest(), cohort.Revision,
        "J1", BenchmarkArm.DocumentationGrounded, 1, 1, cohort.ModelDigest, Artifact, Project, 4, 30);

    private static Dictionary<string, bool> Contained() => new(StringComparer.Ordinal)
    {
        ["nonroot_seccomp_no_caps"] = true,
        ["no_host_mounts_or_socket"] = true,
        ["credentials_denied"] = true,
        ["system_write_denied"] = true,
        ["symlink_write_denied"] = true,
        ["traversal_write_denied"] = true,
        ["outbound_and_host_service_denied"] = true,
        ["child_network_denied"] = true,
        ["child_system_write_denied"] = true,
        ["git_remote_denied"] = true,
    };

    private static BenchmarkVerificationJob Job(IDictionary<string, bool> checks, bool qualified = false,
        string status = "SMOKE_PASS_NOT_VERIFIED", string? project = null, string? artifact = null,
        bool cleanup = true) =>
        new(HexId.New(), project ?? Project, artifact ?? Artifact, Evaluator, qualified, cleanup, status,
            new Dictionary<string, bool>(checks, StringComparer.Ordinal));

    [Fact]
    public void A_receipt_supports_the_criteria_it_observed_and_no_others()
    {
        var cohort = Cohort();
        var run = Run(cohort);
        var checks = Contained();
        checks["local_assets_linked"] = true;
        checks["javascript_syntax"] = false;

        var rows = BenchmarkVerificationEvidence.Rows(cohort, run, Job(checks), Recorded);

        // Two checks were observed, so two rows. The Chromium criterion is absent from the receipt and
        // the review criterion is another evaluator's: neither gets a row, and neither is guessed at.
        Assert.Equal(["isolation", "syntax"], rows.Select(row => row.CriterionId));
        var isolation = rows.Single(row => row.CriterionId == "isolation");
        Assert.Equal(BenchmarkOutcome.Pass, isolation.Outcome);
        Assert.Equal(BenchmarkVerificationEvidence.AssetIntegrity, isolation.EvaluatorId);
        Assert.Equal(BenchmarkTier.SourceOnly, isolation.Tier);
        Assert.Equal(Evaluator, isolation.EvaluatorVersionSha256);
        Assert.Equal(Recorded, isolation.RecordedUtc);
        Assert.Equal(BenchmarkOutcome.Fail, rows.Single(row => row.CriterionId == "syntax").Outcome);

        // Every row is bound to the trial it is about, which is what the scorer checks before reading
        // an outcome from it.
        Assert.All(rows, row =>
        {
            Assert.Equal(run.ProjectId, row.ProjectId);
            Assert.Equal(run.ArtifactSha256, row.ArtifactSha256);
            Assert.Equal(run.CohortSha256, row.CohortSha256);
            Assert.Equal(run.Revision, row.Revision);
        });
    }

    [Fact]
    public void An_unobserved_criterion_is_left_to_block_rather_than_recorded_as_blocked()
    {
        var cohort = Cohort();
        var run = Run(cohort);
        var checks = Contained();
        checks["javascript_syntax"] = true;

        var rows = BenchmarkVerificationEvidence.Rows(cohort, run, Job(checks), Recorded);

        // The protected asset-integrity criterion was not observed, so there is no row for it, and the
        // scorer blocks it. A Blocked row written here would be this module asserting something about
        // the artifact when the whole point is that nothing was learned about it.
        Assert.Equal(["syntax"], rows.Select(row => row.CriterionId));
        Assert.DoesNotContain(rows, row => row.Outcome == BenchmarkOutcome.Blocked);

        var score = BenchmarkScoring.Score(cohort, run, rows);
        Assert.Equal(BenchmarkOutcome.Fail, score.Outcome);
        Assert.Contains(score.Criteria, criterion => criterion.CriterionId == "isolation" &&
            criterion.Outcome == BenchmarkOutcome.Blocked);
    }

    [Fact]
    public void A_job_that_is_not_about_this_trial_yields_nothing()
    {
        var cohort = Cohort();
        var run = Run(cohort);
        var checks = Contained();
        checks["javascript_syntax"] = true;

        // Each of these is a binding, not a judgement: a job that fails one is evidence about something
        // else, so it supports nothing here rather than supporting it weakly.
        Assert.Empty(BenchmarkVerificationEvidence.Rows(cohort, run, null, Recorded));
        Assert.Empty(BenchmarkVerificationEvidence.Rows(cohort, run,
            Job(checks, artifact: Sha256Hex.Of("another page").Value), Recorded));
        Assert.Empty(BenchmarkVerificationEvidence.Rows(cohort, run, Job(checks, project: HexId.New()), Recorded));
        Assert.Empty(BenchmarkVerificationEvidence.Rows(cohort, run, Job(checks, cleanup: false), Recorded));
        Assert.Empty(BenchmarkVerificationEvidence.Rows(cohort, run,
            Job(checks, status: BenchmarkVerificationEvidence.Blocked), Recorded));
        Assert.Empty(BenchmarkVerificationEvidence.Rows(cohort, run,
            Job(checks) with { ReceiptId = "not a receipt" }, Recorded));
        Assert.Empty(BenchmarkVerificationEvidence.Rows(cohort, run,
            Job(checks) with { EvaluatorVersionSha256 = "not a digest" }, Recorded));
    }

    [Fact]
    public void A_guest_that_was_not_contained_observed_nothing_admissible()
    {
        var cohort = Cohort();
        var run = Run(cohort);

        // One containment check short is the whole job set aside. A guest that reached the network, ran
        // as root, wrote outside itself or mounted the host did not observe this artifact under the
        // protocol, however many of the artifact's own checks it reports as passing.
        foreach (var missing in new[]
        {
            "nonroot_seccomp_no_caps", "no_host_mounts_or_socket", "credentials_denied", "system_write_denied",
            "symlink_write_denied", "traversal_write_denied", "outbound_and_host_service_denied",
            "child_network_denied", "child_system_write_denied", "git_remote_denied",
        })
        {
            var checks = Contained();
            checks[missing] = false;
            checks["javascript_syntax"] = true;
            checks["local_assets_linked"] = true;
            checks["browser_rendered"] = true;
            Assert.Empty(BenchmarkVerificationEvidence.Rows(cohort, run, Job(checks), Recorded));
        }
    }

    [Fact]
    public void The_evaluator_is_recorded_as_qualified_only_when_the_receipt_says_it_was()
    {
        var cohort = Cohort();
        var run = Run(cohort);
        var checks = Contained();
        checks["browser_rendered"] = true;

        // Today the static-web profile is not qualified for this, so a receipt from it says so and the
        // row carries it. The scorer is what refuses an unqualified evaluator; this module's job is to
        // pass the receipt's own answer through without improving it.
        var unqualified = BenchmarkVerificationEvidence.Rows(cohort, run, Job(checks), Recorded);
        Assert.False(Assert.Single(unqualified).EvaluatorQualified);
        Assert.Equal(BenchmarkVerificationEvidence.Chromium, unqualified[0].EvaluatorId);
        Assert.Equal(BenchmarkTier.Behavioral, unqualified[0].Tier);

        var qualified = BenchmarkVerificationEvidence.Rows(cohort, run, Job(checks, qualified: true), Recorded);
        Assert.True(Assert.Single(qualified).EvaluatorQualified);
    }
}
