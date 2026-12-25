using CodingAssistant.Application.Benchmark;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Tests;

/// <summary>
/// One whole review trial, driven with no model at all: the frozen artifact is opened, the product's own
/// review flow saves where the review says things are, and the trial submits exactly those places. It
/// also checks what the sealed evaluator then makes of that submission, because a review trial is only
/// worth running if what it produces is something the evaluator can judge.
/// </summary>
public sealed class Aei1ReviewRehearsalTests : IDisposable
{
    private readonly TestHost _host = TestHost.Open();

    public void Dispose() => _host.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly string Runtime = Sha256Hex.Of("review rehearsal runtime").Value;

    private Aei1TrialDriver Driver(Aei1Schedule schedule) =>
        new(_host, schedule, Sha256Hex.Of("rehearsed model").Value);

    [Fact]
    public async Task A_review_trial_submits_the_places_it_found_in_the_frozen_artifact()
    {
        var schedule = Aei1Schedule.Read(Runtime);
        var slot = schedule.Runnable.First(entry => schedule.Cohort.Case(entry.CaseId).Family == "review");
        var subject = schedule.Cohort.Case(slot.CaseId);

        // The seeded defect of Q1 is in notes.js, in total. A model that finds it answers like this.
        _host.Chat.ReviewReplies.Enqueue("""{"files":["notes.js"]}""");
        _host.Chat.ReviewReplies.Enqueue("""
            {"summary":"The total drops the first note, because the loop starts at one instead of zero.",
            "findings":[{"path":"notes.js","symbol":"total"}],"verdicts":[]}
            """);

        var outcome = await Driver(schedule).RunAsync(slot, Token);
        var run = outcome.Run ?? throw new InvalidOperationException(outcome.NotRun);
        var submission = outcome.Submission ?? throw new InvalidOperationException("The review submitted nothing.");

        // A review changes nothing, so the artifact the trial produced is the one it reviewed.
        Assert.Equal(subject.StartingArtifactSha256, run.ArtifactSha256);
        Assert.Equal(subject.StartingArtifactSha256, submission.ArtifactSha256);
        Assert.Equal(new BenchmarkFinding("notes.js", "total"), Assert.Single(submission.Findings));

        // And the sealed evaluator, which the driver never calls, judges that submission met both of
        // Q1's criteria. This is the end of the chain the review family needed.
        var expectations = BenchmarkReviewEvaluator.Read(
            File.ReadAllText(Path.Combine(Aei1.Folder, "expectations", subject.CaseId + ".json")));
        var judged = BenchmarkReviewEvaluator.Judge(expectations, submission,
            [.. Aei1.StartingArtifact(subject).Select(file => (file.Path, file.Text))]);
        Assert.All(judged, judgement => Assert.Equal(BenchmarkOutcome.Pass, judgement.Outcome));
    }

    [Fact]
    public async Task A_review_that_names_code_the_snapshot_does_not_hold_submits_nothing()
    {
        var schedule = Aei1Schedule.Read(Runtime);
        var slot = schedule.Runnable.First(entry => schedule.Cohort.Case(entry.CaseId).Family == "review");
        var subject = schedule.Cohort.Case(slot.CaseId);

        // Three answers, each about a file that is not in the snapshot at all.
        for (var i = 0; i < 3; i++)
        {
            _host.Chat.ReviewReplies.Enqueue("""{"files":["notes.js"]}""");
            _host.Chat.ReviewReplies.Enqueue("""
                {"summary":"The server rejects a note whose title is empty, somewhere in the backend.",
                "findings":[{"path":"server.js","symbol":"reject"}],"verdicts":[]}
                """);
        }

        var outcome = await Driver(schedule).RunAsync(slot, Token);
        var submission = outcome.Submission ?? throw new InvalidOperationException("The review submitted nothing.");

        // The trial ran and is recorded. It found nothing in the snapshot, because a place that is not
        // in the snapshot is not saved -- so the submission is empty rather than a claim about code that
        // does not exist, and Q1's first criterion then fails on the evidence.
        Assert.NotNull(outcome.Run);
        Assert.Empty(submission.Findings);

        var expectations = BenchmarkReviewEvaluator.Read(
            File.ReadAllText(Path.Combine(Aei1.Folder, "expectations", subject.CaseId + ".json")));
        var judged = BenchmarkReviewEvaluator.Judge(expectations, submission,
            [.. Aei1.StartingArtifact(subject).Select(file => (file.Path, file.Text))]);
        Assert.Equal(BenchmarkOutcome.Fail,
            judged.Single(judgement => judgement.CriterionId == "finds-known").Outcome);
    }
}
