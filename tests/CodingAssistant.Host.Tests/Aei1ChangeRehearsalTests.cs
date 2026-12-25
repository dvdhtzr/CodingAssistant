using CodingAssistant.Application.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Tests;

/// <summary>
/// One whole change trial, driven with no model at all: the frozen artifact is opened, the product's
/// own change flow proposes an edit to it, and the trial reports the artifact that results. It is the
/// check that the change family can be driven before the owner's host is spent finding that out.
/// </summary>
public sealed class Aei1ChangeRehearsalTests : IDisposable
{
    private readonly TestHost _host = TestHost.Open();

    public void Dispose() => _host.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly string Runtime = Sha256Hex.Of("change rehearsal runtime").Value;

    /// <summary>A line of the file that occurs exactly once, so an edit can anchor to it.</summary>
    private static string Anchor(string text) =>
        text.Split('\n').First(line => line.Trim().Length > 8
            && text.Split(line, StringSplitOptions.None).Length == 2);

    [Fact]
    public async Task A_change_trial_starts_from_the_frozen_artifact_and_reports_the_one_it_produced()
    {
        var schedule = Aei1Schedule.Read(Runtime);
        var slot = schedule.Runnable.First(entry => schedule.Cohort.Case(entry.CaseId).Family == "change");
        var subject = schedule.Cohort.Case(slot.CaseId);
        var started = Aei1.StartingArtifact(subject);
        var edited = started.Single(file => file.Path == "notes.js");
        var anchor = Anchor(edited.Text);

        // Two scripted answers, in the shape the change agent requires: which file to read, then one
        // exact replacement in it. No model is asked anything.
        _host.Chat.ChangeReplies.Enqueue("""{"files":["notes.js"]}""");
        _host.Chat.ChangeReplies.Enqueue("SUMMARY: The notes list now says where it came from.\n"
            + "FILE: notes.js\n<<<<<<< SEARCH\n" + anchor + "\n=======\n" + anchor
            + "\n// Rehearsed, not written by a model.\n>>>>>>> REPLACE");

        var driver = new Aei1TrialDriver(_host, schedule, Sha256Hex.Of("rehearsed model").Value);
        var outcome = await driver.RunAsync(slot, Token);

        var run = outcome.Run ?? throw new InvalidOperationException(outcome.NotRun);
        Assert.Null(outcome.NotRun);
        Assert.Equal(slot.CaseId, run.CaseId);

        // The trial produced the frozen artifact with that edit applied, and the digest is computed
        // from the files rather than from anything said about them.
        var expected = Aei1.Applied(started, [.. started.Select(file => file.Path == edited.Path
            ? new Domain.Changes.ChangedFile(file.Path, file.Text,
                file.Text.Replace(anchor, anchor + "\n// Rehearsed, not written by a model.", StringComparison.Ordinal))
            : new Domain.Changes.ChangedFile(file.Path, file.Text, file.Text))]);
        Assert.Equal(BenchmarkCohortFile.Artifact(expected), run.ArtifactSha256);

        // And it is not the artifact it started from, which is the whole evidence that a change happened.
        Assert.NotEqual(subject.StartingArtifactSha256, run.ArtifactSha256);
    }

    [Fact]
    public async Task A_change_the_model_never_proposed_is_reported_as_changing_nothing()
    {
        var schedule = Aei1Schedule.Read(Runtime);
        var slot = schedule.Runnable.First(entry => schedule.Cohort.Case(entry.CaseId).Family == "change");
        var subject = schedule.Cohort.Case(slot.CaseId);

        // Nothing is enqueued, so the writer's answers are the empty default and no edit is accepted.
        var driver = new Aei1TrialDriver(_host, schedule, Sha256Hex.Of("rehearsed model").Value);
        var outcome = await driver.RunAsync(slot, Token);

        // The trial still happened and is still recorded. What it produced is the artifact it started
        // from, so the scorer reads it as having changed nothing -- which is what happened. It is not
        // recorded as a trial that was never run, and not as a pass.
        var run = outcome.Run ?? throw new InvalidOperationException(outcome.NotRun);
        Assert.Equal(subject.StartingArtifactSha256, run.ArtifactSha256);
    }
}
