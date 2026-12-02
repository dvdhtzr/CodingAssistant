using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;

namespace CodingAssistant.Domain.Tests;

public sealed class JobLifecycleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static Job NewJob(int maxAttempts = 1) => Job.Create("test", null, "{}", null, maxAttempts, Now);

    [Fact]
    public void Happy_path_runs_to_success()
    {
        var job = NewJob();

        job.Admit(Now);
        job.Start(Now);
        job.Succeed(Now);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(1, job.Attempt);
        Assert.True(job.IsTerminal);
    }

    [Fact]
    public void Retryable_failure_requeues_until_attempts_run_out()
    {
        var job = NewJob(maxAttempts: 2);

        job.Admit(Now);
        job.Start(Now);
        job.Fail(ErrorCode.LocalModelUnavailable, retryable: true, Now);
        Assert.Equal(JobState.Queued, job.State);

        job.Admit(Now);
        job.Start(Now);
        job.Fail(ErrorCode.LocalModelUnavailable, retryable: true, Now);
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("LOCAL_MODEL_UNAVAILABLE", job.ErrorCode);
    }

    [Fact]
    public void Interrupted_job_is_resumed_only_by_an_explicit_call()
    {
        var job = NewJob();
        job.Admit(Now);
        job.Start(Now);

        job.Interrupt(Now);
        Assert.Equal(JobState.Interrupted, job.State);
        Assert.False(job.IsTerminal);

        job.Resume(Now);
        Assert.Equal(JobState.Queued, job.State);
    }

    [Fact]
    public void Finished_jobs_cannot_be_resumed_or_cancelled()
    {
        var job = NewJob();
        job.Admit(Now);
        job.Start(Now);
        job.Succeed(Now);

        Assert.Throws<DomainException>(() => job.Resume(Now));
        Assert.Throws<DomainException>(() => job.Cancel(Now));
    }

    [Fact]
    public void Queued_job_cannot_skip_admission()
    {
        Assert.Throws<DomainException>(() => NewJob().Start(Now));
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("kind", 0)]
    [InlineData("kind", 11)]
    public void Invalid_jobs_are_rejected(string kind, int maxAttempts)
    {
        Assert.Throws<DomainException>(() => Job.Create(kind, null, "{}", null, maxAttempts, Now));
    }
}

public sealed class ProjectTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_trims_and_assigns_identity()
    {
        var project = Project.Create(HexId.New(), "  Notes  ", "  Build offline notes  ", Now);

        Assert.Equal("Notes", project.Title);
        Assert.Equal("Build offline notes", project.Objective);
        Assert.True(HexId.IsValid(project.Id.Value));
        Assert.Equal(1, project.Revision);
    }

    [Theory]
    [InlineData(null, "objective")]
    [InlineData("title", "   ")]
    [InlineData("bad\u0001title", "objective")]
    public void Create_rejects_invalid_input(string? title, string objective)
    {
        var error = Assert.Throws<DomainException>(() => Project.Create(HexId.New(), title, objective, Now));
        Assert.Equal(ErrorCode.InvalidInput, error.Error);
    }

    [Fact]
    public void Activity_payload_size_is_bounded()
    {
        var oversized = "\"" + new string('x', ActivityEvent.MaxPayloadLength) + "\"";

        Assert.Throws<DomainException>(() =>
            ActivityEvent.Create(ProjectId.New(), "JobQueued", Now, new ActivityDetails(PayloadJson: oversized)));
    }
}
