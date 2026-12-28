using CodingAssistant.Application.Benchmark;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Changes;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Tests;

/// <summary>
/// The AEI-1 trial harness, rehearsed with no model at all. Everything the real run depends on is
/// exercised here — the frozen order, the arm condition, the ledger and its resume, the composed
/// report — so that the owner's host is spent on trials and not on finding out that the loop was
/// wrong. A rehearsal is never a baseline, and the last test here is the one that says so.
/// </summary>
public sealed class Aei1RehearsalTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly string Runtime = Sha256Hex.Of("rehearsal runtime").Value;

    private static Aei1Schedule Schedule() => Aei1Schedule.Read(Runtime);

    [Fact]
    public void The_harness_reads_the_frozen_order_and_refuses_one_the_rules_would_not_produce()
    {
        var schedule = Schedule();

        // Derived from the cohort and the frozen seed, then checked against the file. Both have to
        // agree: the file alone could have drifted, and the rules alone could be run against a cohort
        // nobody froze.
        Assert.Equal(42, schedule.Plan.Trials.Count);
        Assert.Equal(schedule.Cohort.Digest(), schedule.Plan.CohortSha256);
        Assert.Equal(2, schedule.Cohort.Revision);
        Assert.All(schedule.Cohort.Cases, entry => Assert.All(schedule.Cohort.Arms, arm =>
            Assert.Equal(schedule.Cohort.Repeats,
                schedule.Plan.Trials.Count(trial => trial.CaseId == entry.CaseId && trial.Arm == arm))));

        // The two trials of a pair sit next to each other, so the warm and cold conditions are as alike
        // as the harness can make them. A driver that ran them apart would be measuring the day.
        foreach (var pair in schedule.Plan.Trials.GroupBy(trial => trial.PairId, StringComparer.Ordinal))
        {
            var orders = pair.Select(trial => trial.Order).Order().ToArray();
            Assert.Equal(2, orders.Length);
            Assert.Equal(1, orders[1] - orders[0]);
            Assert.Equal(2, pair.Select(trial => trial.Arm).Distinct().Count());
        }
    }

    [Fact]
    public void Every_case_can_now_be_started()
    {
        var schedule = Schedule();

        // Q2 is judged on where it places three claims, and those claims were written down only inside
        // its sealed expectations. The owner settled it on 2026-12-25: the claim texts may be shown, the
        // expected verdicts stay sealed. With claims/Q2.json there, all forty-two trials can be started.
        Assert.Empty(schedule.Blocked);
        Assert.Equal(42, schedule.Runnable.Count);
    }

    [Fact]
    public void What_a_claim_shows_carries_no_answer_to_it()
    {
        var schedule = Schedule();

        foreach (var subject in schedule.Cohort.Cases)
        {
            var claims = Aei1.Claims(subject);
            if (claims.Count == 0)
            {
                continue;
            }

            var sealedText = File.ReadAllText(Path.Combine(Aei1.Folder, "expectations", subject.CaseId + ".json"));
            var expectations = BenchmarkReviewEvaluator.Read(sealedText);
            var expected = expectations.Criteria.Values.Select(rule => rule.Verdicts).OfType<IReadOnlyDictionary<string, BenchmarkVerdict>>()
                .SelectMany(verdicts => verdicts).ToDictionary(StringComparer.Ordinal);

            foreach (var claim in claims)
            {
                // The id shown is not the id the sealed rules know the claim by, because in this cohort
                // that id IS the verdict expected of it. A model shown "supported: ..." has been handed
                // the answer, and the criterion would then measure nothing.
                Assert.NotEqual(claim.ClaimId, claim.Id, StringComparer.Ordinal);
                Assert.True(expected.ContainsKey(claim.ClaimId),
                    "A shown claim names an id the sealed rules do not judge: its answer could never be matched.");

                // Nor may the id or the text spell a verdict out in any other way.
                foreach (var verdict in Enum.GetNames<BenchmarkVerdict>())
                {
                    Assert.DoesNotContain(verdict, claim.Id, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain(verdict, claim.Text, StringComparison.OrdinalIgnoreCase);
                }
            }

            // Every claim the sealed rules judge is shown, so a case is never scored on one it was not
            // asked about, and the two sides cannot drift apart unnoticed.
            Assert.Equal(expected.Keys.Order(StringComparer.Ordinal),
                claims.Select(claim => claim.ClaimId).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void Every_change_case_opens_the_artifact_the_cohort_froze_and_applying_edits_is_computed_from_it()
    {
        var schedule = Schedule();

        foreach (var subject in schedule.Cohort.Cases.Where(entry => entry.Family == "change"))
        {
            var started = Aei1.StartingArtifact(subject);

            // Found by matching the cohort's own digest, so the harness cannot start a trial from an
            // artifact the cohort did not freeze.
            Assert.Equal(subject.StartingArtifactSha256, BenchmarkCohortFile.Artifact(started));

            // What the trial produced is the frozen artifact with the saved edits applied, computed
            // here. Nothing the model says about its own work reaches the digest.
            var first = started[0];
            var applied = Aei1.Applied(started, [new ChangedFile(first.Path, first.Text, first.Text + "\n// changed\n")]);
            Assert.Equal(started.Count, applied.Count);
            Assert.EndsWith("// changed\n", applied.Single(file => file.Path == first.Path).Text, StringComparison.Ordinal);
            Assert.NotEqual(subject.StartingArtifactSha256, BenchmarkCohortFile.Artifact(applied));

            // An unchanged file is carried through exactly, so the digest covers the whole project and
            // not only the part the model touched.
            Assert.Equal([.. started.Select(file => file.Path)], applied.Select(file => file.Path));
        }
    }

    [Fact]
    public void What_a_case_asks_for_is_the_shown_cohort_and_never_the_sealed_expectations()
    {
        var schedule = Schedule();
        var sealedText = string.Concat(Directory.GetFiles(Path.Combine(Aei1.Folder, "expectations"), "*.json")
            .Select(File.ReadAllText));

        foreach (var subject in schedule.Cohort.Cases)
        {
            var objective = Aei1Task.Objective(subject);
            Assert.Contains(subject.Title, objective, StringComparison.Ordinal);
            Assert.All(subject.Criteria, criterion =>
                Assert.Contains(criterion.Statement, objective, StringComparison.Ordinal));

            // Nothing a case asks for may be a line of its sealed file. The expectations hold the exact
            // inputs and outputs, and a prompt that carried them would be teaching the answer.
            Assert.DoesNotContain(objective, sealedText, StringComparison.Ordinal);
            Assert.DoesNotContain("expectedTotalText", objective, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_ledger_resumes_where_a_run_stopped_and_never_repeats_a_finished_trial()
    {
        var schedule = Schedule();
        var folder = Path.Combine(Path.GetTempPath(), "ca-aei1-rehearsal-" + HexId.New());
        var path = Path.Combine(folder, "ledger.json");
        try
        {
            var ledger = new Aei1Ledger(path, schedule.Cohort.Digest());
            Assert.Empty(ledger.Finished);

            var first = schedule.Runnable.Take(3).Select(Run).ToArray();
            foreach (var run in first)
            {
                ledger.Record(run);
            }

            // A second ledger over the same file is what a resumed run sees.
            var resumed = new Aei1Ledger(path, schedule.Cohort.Digest());
            Assert.Equal(3, resumed.Finished.Count);
            Assert.All(first, run => Assert.True(resumed.Has(run.Order)));
            Assert.False(resumed.Has(schedule.Runnable[3].Order));

            // A ledger from another cohort is not this run's history, so it is ignored rather than
            // resumed into: mixing two frozen sets would be invisible afterwards.
            Assert.Empty(new Aei1Ledger(path, Sha256Hex.Of("another cohort").Value).Finished);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        BenchmarkRun Run(BenchmarkTrialSlot slot) => new(HexId.New(), schedule.Cohort.Digest(),
            schedule.Cohort.Revision, slot.CaseId, slot.Arm, slot.Repeat, slot.Order, schedule.Cohort.ModelDigest,
            Sha256Hex.Of("artifact " + slot.Order).Value, HexId.New(), 4, 30);
    }

    [Fact]
    public void A_rehearsal_composes_a_report_the_marker_still_refuses()
    {
        var schedule = Schedule();
        var runs = schedule.Plan.Trials.Select(slot => new BenchmarkRun(HexId.New(), schedule.Cohort.Digest(),
            schedule.Cohort.Revision, slot.CaseId, slot.Arm, slot.Repeat, slot.Order, schedule.Cohort.ModelDigest,
            Sha256Hex.Of("artifact " + slot.PairId).Value, HexId.New(), 4, 30)).ToArray();
        Assert.All(runs, run => run.Require(schedule.Cohort));

        var report = BenchmarkReport.Compose(schedule.Cohort, schedule.Plan, runs, [],
            BenchmarkEvidenceKind.ModelFree, HexId.New());

        // No evaluator ran, so every figure the harness does not measure is named in the report rather
        // than left out of it, and no criterion passed.
        Assert.Contains(BenchmarkReport.Tokens, report.UnavailableFigures);
        Assert.Contains(BenchmarkReport.RepairAttempts, report.UnavailableFigures);

        var state = BenchmarkMarker.Evaluate(schedule.Cohort, report, reproduction: null, preregistration: null);
        Assert.False(state.Earned);

        // This is the point of rehearsing: a complete, well formed, forty-two trial report that the
        // marker still refuses, because it is not the pinned model on the owner's host. A harness that
        // could earn the marker by running itself would be worth nothing.
        Assert.Contains(BenchmarkMarker.NotActualModel, state.Unmet);
    }

    [Fact]
    public async Task The_driver_runs_a_case_that_starts_from_nothing_and_reports_what_it_spent()
    {
        using var host = TestHost.Open();
        var schedule = Schedule();
        var driver = new Aei1TrialDriver(host, schedule, schedule.Cohort.ModelDigest);
        var slot = schedule.Runnable[0];

        var outcome = await driver.RunAsync(slot, Token);

        var run = Assert.IsType<BenchmarkRun>(outcome.Run);
        Assert.Null(outcome.NotRun);
        Assert.Equal(slot.CaseId, run.CaseId);
        Assert.Equal(slot.Arm, run.Arm);
        Assert.Equal(slot.Order, run.Order);
        Assert.Equal(schedule.Cohort.Digest(), run.CohortSha256);
        Assert.Equal(2, run.Revision);
        _ = HexId.Require(run.ProjectId);
        _ = Sha256Hex.Parse(run.ArtifactSha256);

        // The scripted model reports no token counts, so the total is absent and not zero. That is the
        // honest reading, and it is what makes the figure show up as unavailable in a report.
        Assert.Null(run.Effort.Tokens);
        Assert.InRange(run.ElapsedSeconds, 0, schedule.Cohort.ElapsedSecondsCeiling);
        Assert.InRange(run.InferenceCalls, 0, schedule.Cohort.InferenceCallCeiling);
    }
}
