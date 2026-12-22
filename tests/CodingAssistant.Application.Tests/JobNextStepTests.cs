using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Tests;

/// <summary>The automatic step after a successful job: saved with the success, run at most once, never lost silently.</summary>
public sealed class JobNextStepTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_next_step_is_already_pending_when_it_starts_and_done_afterwards()
    {
        JobNextStep? during = null;
        RunnerFixture? fixture = null;
        var handler = new TestHandler
        {
            Next = async (job, cancellation) => during = (await fixture!.Store.FindAsync(job.Id, cancellation))!.NextStep,
        };
        await using (fixture = new RunnerFixture(handler).Start())
        {
            var id = await EnqueueAsync(fixture);

            var job = await EndedAsync(fixture, id);

            Assert.Equal(JobNextStep.Pending, during);
            Assert.Equal((JobState.Succeeded, JobNextStep.Done), (job.State, job.NextStep));
            Assert.DoesNotContain(fixture.Store.Activity, a => a.Kind == "JobNextStepStopped");
        }
    }

    [Fact]
    public async Task A_job_without_a_next_step_records_none()
    {
        await using var fixture = new RunnerFixture(new TestHandler()).Start();
        var id = await EnqueueAsync(fixture);

        var job = await fixture.Runner.WaitAsync(id, Token).WaitAsync(Timeout, Token);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Null(job.NextStep);
    }

    [Fact]
    public async Task A_failed_job_has_no_next_step()
    {
        var steps = 0;
        var handler = new TestHandler
        {
            Run = (_, _) => Task.FromResult(JobOutcome.Failure(ErrorCode.LocalModelUnavailable)),
            Next = (_, _) => Task.FromResult(Interlocked.Increment(ref steps)),
        };
        var fixture = new RunnerFixture(handler).Start();
        var id = await EnqueueAsync(fixture);
        var job = await fixture.Runner.WaitAsync(id, Token).WaitAsync(Timeout, Token);
        await fixture.DisposeAsync();

        Assert.Equal(JobState.Failed, job.State);
        Assert.Null(job.NextStep);
        Assert.Equal(0, steps);
    }

    [Theory]
    [InlineData(true, "LOCAL_MODEL_UNAVAILABLE")]
    [InlineData(false, "INTERNAL_ERROR")]
    public async Task An_error_in_the_next_step_is_shown_and_keeps_the_result(bool known, string reason)
    {
        var steps = 0;
        var handler = new TestHandler
        {
            Next = (_, _) =>
            {
                Interlocked.Increment(ref steps);
                throw known ? new DomainException(ErrorCode.LocalModelUnavailable) : new InvalidOperationException("private detail");
            },
        };
        await using var fixture = new RunnerFixture(handler).Start();
        var id = await EnqueueAsync(fixture);

        var job = await EndedAsync(fixture, id);

        Assert.Equal((JobState.Succeeded, JobNextStep.Stopped), (job.State, job.NextStep));
        var shown = Assert.Single(fixture.Store.Activity, a => a.Kind == "JobNextStepStopped");
        Assert.Equal(id.Value, shown.ReferenceId);
        Assert.Contains(reason, shown.PayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("private detail", shown.PayloadJson, StringComparison.Ordinal);
        Assert.Equal(1, steps);
    }

    [Fact]
    public async Task A_shutdown_during_the_next_step_is_shown_after_the_restart_and_the_step_never_starts_again()
    {
        var steps = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new TestHandler
        {
            Next = async (_, cancellation) =>
            {
                Interlocked.Increment(ref steps);
                entered.TrySetResult();
                await Task.Delay(System.Threading.Timeout.Infinite, cancellation);
            },
        };
        var fixture = new RunnerFixture(handler).Start();
        var id = await EnqueueAsync(fixture);
        await entered.Task.WaitAsync(Timeout, Token);
        await fixture.DisposeAsync();
        var left = (await fixture.Store.FindAsync(id, Token))!;
        Assert.Equal((JobState.Succeeded, JobNextStep.Pending), (left.State, left.NextStep));

        await using var restarted = new RunnerFixture(handler);
        restarted.Store.Put(left);
        await restarted.Runner.RecoverAsync(Token);
        restarted.Start();
        await Task.Delay(200, Token);

        var job = (await restarted.Store.FindAsync(id, Token))!;
        Assert.Equal((JobState.Succeeded, JobNextStep.Stopped), (job.State, job.NextStep));
        Assert.Contains("RESTART", Assert.Single(restarted.Store.Activity).PayloadJson, StringComparison.Ordinal);
        Assert.Equal(1, steps);
        await Assert.ThrowsAsync<DomainException>(() => restarted.Runner.ResumeAsync(id, Token));
    }

    private static Task<JobId> EnqueueAsync(RunnerFixture fixture) =>
        fixture.Runner.EnqueueAsync(TestHandler.DefaultKind, ProjectId.New(), new { }, null, Token);

    private static async Task<Job> EndedAsync(RunnerFixture fixture, JobId id)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(Timeout);
        while (true)
        {
            if (await fixture.Store.FindAsync(id, limit.Token) is { NextStep: JobNextStep.Done or JobNextStep.Stopped } job)
            {
                return job;
            }

            await Task.Delay(10, limit.Token);
        }
    }
}
