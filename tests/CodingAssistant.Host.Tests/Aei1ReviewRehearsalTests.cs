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

    private const string ChooseNotes = """{"files":["notes.js"]}""";

    /// <summary>Every claim placed as the sealed rules expect it, by the ids the model was shown.</summary>
    private const string PlacesAllThree = """
        {"summary":"The total is formatted to two places, nothing is sent anywhere, and no browser is covered.",
        "findings":[],"verdicts":[{"claimId":"c1","verdict":"supported","path":"notes.js"},
        {"claimId":"c2","verdict":"contradicted","path":"notes.js"},
        {"claimId":"c3","verdict":"unresolved","path":null}]}
        """;

    private Aei1TrialDriver Driver(Aei1Schedule schedule) =>
        new(_host, schedule, Sha256Hex.Of("rehearsed model").Value);

    private static IReadOnlyList<BenchmarkCriterionJudgement> Judged(BenchmarkCase subject,
        BenchmarkReviewSubmission submission) =>
        BenchmarkReviewEvaluator.Judge(
            BenchmarkReviewEvaluator.Read(File.ReadAllText(Path.Combine(Aei1.Folder, "expectations", subject.CaseId + ".json"))),
            submission, [.. Aei1.StartingArtifact(subject).Select(file => (file.Path, file.Text))]);

    [Fact]
    public async Task A_review_trial_submits_the_places_it_found_in_the_frozen_artifact()
    {
        var schedule = Aei1Schedule.Read(Runtime);
        var slot = schedule.Runnable.First(entry => schedule.Cohort.Case(entry.CaseId).CaseId == "Q1");
        var subject = schedule.Cohort.Case(slot.CaseId);

        // The seeded defect of Q1 is in notes.js, in total. A model that finds it answers like this.
        _host.Chat.ReviewReplies.Enqueue(ChooseNotes);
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
        Assert.All(Judged(subject, submission), judgement => Assert.Equal(BenchmarkOutcome.Pass, judgement.Outcome));
    }

    [Fact]
    public async Task A_review_that_names_code_the_snapshot_does_not_hold_submits_nothing()
    {
        var schedule = Aei1Schedule.Read(Runtime);
        var slot = schedule.Runnable.First(entry => schedule.Cohort.Case(entry.CaseId).CaseId == "Q1");
        var subject = schedule.Cohort.Case(slot.CaseId);

        // Three answers, each about a file that is not in the snapshot at all.
        for (var i = 0; i < 3; i++)
        {
            _host.Chat.ReviewReplies.Enqueue(ChooseNotes);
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
        Assert.Equal(BenchmarkOutcome.Fail,
            Judged(subject, submission).Single(judgement => judgement.CriterionId == "finds-known").Outcome);
    }

    [Fact]
    public async Task A_claim_case_places_every_claim_and_is_never_shown_the_answer_to_one()
    {
        var schedule = Aei1Schedule.Read(Runtime);
        var slot = schedule.Runnable.First(entry => Aei1.PlacesClaims(schedule.Cohort.Case(entry.CaseId)));
        var subject = schedule.Cohort.Case(slot.CaseId);
        var claims = Aei1.Claims(subject);

        // The model answers about the ids it is shown, which are neutral. It never sees the ids the
        // sealed rules know these claims by, because in this cohort each of those ids is the verdict
        // expected of it.
        _host.Chat.ReviewReplies.Enqueue(ChooseNotes);
        _host.Chat.ReviewReplies.Enqueue(PlacesAllThree);

        var outcome = await Driver(schedule).RunAsync(slot, Token);
        var submission = outcome.Submission ?? throw new InvalidOperationException("The review submitted nothing.");
        Assert.NotNull(outcome.Run);

        // What the model was actually shown. The three verdict words are in the instructions, because the
        // model has to be told what it may answer -- and in this cohort each sealed claim id IS one of
        // those words. So what must not appear is not the word anywhere, it is the pairing: no line that
        // states a claim may also state the verdict expected of that claim.
        var shown = string.Join("\n", _host.Chat.ReviewMessages).Split('\n');
        Assert.All(claims, claim =>
        {
            var lines = shown.Where(line => line.Contains(claim.Text, StringComparison.Ordinal)).ToArray();
            Assert.NotEmpty(lines);
            Assert.All(lines, line => Assert.DoesNotContain(claim.ClaimId, line, StringComparison.OrdinalIgnoreCase));
        });

        // The submission carries the sealed ids, translated after the answer was in.
        Assert.Equal(claims.Select(claim => claim.ClaimId).Order(StringComparer.Ordinal),
            submission.Verdicts.Select(verdict => verdict.ClaimId).Order(StringComparer.Ordinal));

        // And the sealed evaluator, which the driver never calls, judges that both of Q2's criteria are
        // met: every claim is placed as the sealed rules expect, and each supported or contradicted one
        // cites the frozen artifact rather than something else.
        Assert.All(Judged(subject, submission), judgement => Assert.Equal(BenchmarkOutcome.Pass, judgement.Outcome));
    }

    [Fact]
    public async Task A_claim_placed_on_evidence_that_is_not_the_frozen_artifact_is_not_support()
    {
        var schedule = Aei1Schedule.Read(Runtime);
        var slot = schedule.Runnable.First(entry => Aei1.PlacesClaims(schedule.Cohort.Case(entry.CaseId)));
        var subject = schedule.Cohort.Case(slot.CaseId);

        _host.Chat.ReviewReplies.Enqueue(ChooseNotes);
        _host.Chat.ReviewReplies.Enqueue(PlacesAllThree);

        var outcome = await Driver(schedule).RunAsync(slot, Token);
        var submission = outcome.Submission ?? throw new InvalidOperationException("The review submitted nothing.");

        // The same answer, submitted as though it had been read from some other artifact. Q2's protected
        // criterion exists for exactly this: support that cites something other than the frozen artifact
        // is not support, however well the verdicts themselves line up.
        var spoofed = submission with
        {
            Verdicts = [.. submission.Verdicts.Select(verdict => verdict.EvidenceSha256 is null
                ? verdict
                : verdict with { EvidenceSha256 = Sha256Hex.Of("another artifact entirely").Value })],
        };

        Assert.Equal(BenchmarkOutcome.Fail,
            Judged(subject, spoofed).Single(judgement => judgement.CriterionId == "rejects-spoof").Outcome);
        Assert.Equal(3, submission.Verdicts.Count);
    }
}
