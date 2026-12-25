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
    public void Only_a_case_whose_claims_are_shown_nowhere_is_not_run_and_it_says_why()
    {
        var schedule = Schedule();

        // Q2 is judged on where it places three claims, and those claims are written down in exactly one
        // place: its sealed expectations file, whose own first line forbids putting any part of it in
        // front of a model. Nothing unsealed states them, so the case cannot be put to a model at all.
        // Showing them is the owner's to decide, and until it is decided those six trials are recorded
        // as not run, with that reason, rather than run with the claims left out and reported as a case
        // that placed none of them.
        Assert.Equal(["Q2"],
            schedule.Blocked.Select(slot => slot.CaseId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        Assert.Equal(["J1", "J2", "Q1", "R1", "R2", "R3"],
            schedule.Runnable.Select(slot => slot.CaseId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        Assert.Equal(6, schedule.Blocked.Count);
        Assert.Equal(36, schedule.Runnable.Count);
        Assert.Equal(42, schedule.Blocked.Count + schedule.Runnable.Count);

        var slot = schedule.Blocked[0];
        var skipped = Aei1TrialOutcome.Skipped(slot, Aei1.NoShownClaims);
        Assert.Null(skipped.Run);
        Assert.Equal(Aei1.NoShownClaims, skipped.NotRun);
    }

    [Fact]
    public void No_part_of_a_sealed_file_is_ever_what_a_case_shows()
    {
        var schedule = Schedule();

        // The claims a case shows come from an unsealed file or from nowhere. This is the test that
        // keeps it that way if such a file is ever added: every claim it states must be absent from
        // every sealed expectations file, or it is a sealed value being read back out through the
        // front door.
        var sealedText = string.Concat(Directory.GetFiles(Path.Combine(Aei1.Folder, "expectations"), "*.json")
            .Select(File.ReadAllText));

        foreach (var subject in schedule.Cohort.Cases)
        {
            foreach (var claim in Aei1.Claims(subject))
            {
                Assert.DoesNotContain(claim.Text, sealedText, StringComparison.Ordinal);
            }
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
