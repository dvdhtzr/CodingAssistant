using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Application.Tests;

public sealed class JobRunnerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Job_runs_to_success_and_records_each_state_as_activity()
    {
        var project = ProjectId.New();
        var handler = new TestHandler();
        await using var fixture = new RunnerFixture(handler).Start();

        var id = await fixture.Runner.EnqueueAsync(TestHandler.DefaultKind, project, new { value = 1 }, null, Token);
        var finished = await fixture.Runner.WaitAsync(id, Token).WaitAsync(TestLimits.Stuck, Token);

        Assert.Equal(JobState.Succeeded, finished.State);
        Assert.Equal(1, handler.Runs);
        Assert.Equal(["JobQueued", "JobRunning", "JobSucceeded"], fixture.Store.Activity.Select(a => a.Kind));
        Assert.All(fixture.Notifier.Notified, notified => Assert.Equal(project, notified));
    }

    [Fact]
    public async Task Payload_reaches_the_handler()
    {
        int? received = null;
        var handler = new TestHandler
        {
            Run = (job, _) =>
            {
                received = job.Payload<Payload>().Value;
                return Task.FromResult(JobOutcome.Success);
            },
        };
        await using var fixture = new RunnerFixture(handler).Start();

        var id = await fixture.Runner.EnqueueAsync(TestHandler.DefaultKind, null, new Payload(42), null, Token);
        await fixture.Runner.WaitAsync(id, Token).WaitAsync(TestLimits.Stuck, Token);

        Assert.Equal(42, received);
    }

    [Fact]
    public async Task Retryable_failures_are_retried_up_to_the_limit()
    {
        var handler = new TestHandler
        {
            MaxAttempts = 3,
            Run = (_, _) => Task.FromResult(JobOutcome.Failure(ErrorCode.LocalModelUnavailable, retryable: true)),
        };
        await using var fixture = new RunnerFixture(handler).Start();

        var id = await fixture.Runner.EnqueueAsync(TestHandler.DefaultKind, null, new { }, null, Token);
        var finished = await fixture.Runner.WaitAsync(id, Token).WaitAsync(TestLimits.Stuck, Token);

        Assert.Equal(JobState.Failed, finished.State);
        Assert.Equal(3, handler.Runs);
        Assert.Equal(3, finished.Attempt);
    }

    [Fact]
    public async Task Refused_admission_fails_the_job_without_running_it()
    {
        var handler = new TestHandler { RefuseWith = ErrorCode.StaleRevision };
        await using var fixture = new RunnerFixture(handler).Start();

        var id = await fixture.Runner.EnqueueAsync(TestHandler.DefaultKind, null, new { }, null, Token);
        var finished = await fixture.Runner.WaitAsync(id, Token).WaitAsync(TestLimits.Stuck, Token);

        Assert.Equal(JobState.Failed, finished.State);
        Assert.Equal(ErrorCode.StaleRevision.Code, finished.ErrorCode);
        Assert.Equal(0, handler.Runs);
    }

    [Fact]
    public async Task Owner_cancel_stops_a_running_job()
    {
        var handler = new TestHandler
        {
            Run = async (_, cancellation) =>
            {
                await Task.Delay(System.Threading.Timeout.Infinite, cancellation);
                return JobOutcome.Success;
            },
        };
        await using var fixture = new RunnerFixture(handler).Start();

        var id = await fixture.Runner.EnqueueAsync(TestHandler.DefaultKind, null, new { }, null, Token);
        await handler.Started.Task.WaitAsync(TestLimits.Stuck, Token);
        await fixture.Runner.CancelAsync(id, Token);
        var finished = await fixture.Runner.WaitAsync(id, Token).WaitAsync(TestLimits.Stuck, Token);

        Assert.Equal(JobState.Cancelled, finished.State);
    }

    [Fact]
    public async Task Cancelling_a_queued_job_prevents_it_from_running()
    {
        var handler = new TestHandler();
        await using var fixture = new RunnerFixture(handler); // Not started: the job stays queued.

        var id = await fixture.Runner.EnqueueAsync(TestHandler.DefaultKind, null, new { }, null, Token);
        await fixture.Runner.CancelAsync(id, Token);
        fixture.Start();
        var finished = await fixture.Runner.WaitAsync(id, Token).WaitAsync(TestLimits.Stuck, Token);

        Assert.Equal(JobState.Cancelled, finished.State);
        Assert.Equal(0, handler.Runs);
    }

    [Fact]
    public async Task Shutdown_interrupts_a_running_job_and_only_an_explicit_resume_restarts_it()
    {
        var calls = 0;
        var handler = new TestHandler
        {
            Run = async (_, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    await Task.Delay(System.Threading.Timeout.Infinite, cancellation);
                }

                return JobOutcome.Success;
            },
        };
        var fixture = new RunnerFixture(handler).Start();
        var id = await fixture.Runner.EnqueueAsync(TestHandler.DefaultKind, null, new { }, null, Token);
        await handler.Started.Task.WaitAsync(TestLimits.Stuck, Token);

        await fixture.StopAsync();
        Assert.Equal(JobState.Interrupted, (await fixture.Store.FindAsync(id, Token))!.State);

        // A new process with the same store: recovery must not run the job by itself.
        await using var restarted = new RunnerFixture(handler);
        var store = restarted.Store;
        store.Put((await fixture.Store.FindAsync(id, Token))!);
        restarted.Start();
        await Task.Delay(200, Token);
        Assert.Equal(JobState.Interrupted, (await store.FindAsync(id, Token))!.State);

        await restarted.Runner.ResumeAsync(id, Token);
        var finished = await restarted.Runner.WaitAsync(id, Token).WaitAsync(TestLimits.Stuck, Token);
        Assert.Equal(JobState.Succeeded, finished.State);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Recovery_marks_unfinished_jobs_interrupted()
    {
        await using var fixture = new RunnerFixture(new TestHandler());
        var running = Job.Create(TestHandler.DefaultKind, null, "{}", null, 1, DateTimeOffset.UtcNow);
        running.Admit(DateTimeOffset.UtcNow);
        running.Start(DateTimeOffset.UtcNow);
        fixture.Store.Put(running);

        await fixture.Runner.RecoverAsync(Token);

        Assert.Equal(JobState.Interrupted, (await fixture.Store.FindAsync(running.Id, Token))!.State);
    }

    [Theory]
    [InlineData("Success")]
    [InlineData("Failure")]
    [InlineData("Retry")]
    public async Task Recovery_fences_late_worker_outcomes_and_explicit_resume_until_attempt_drains(string response)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new TestHandler
        {
            MaxAttempts = 3,
            Run = async (_, _) =>
            {
                // Simulate a provider that returns even after the durable attempt is interrupted.
                await release.Task;
                return response switch
                {
                    "Success" => JobOutcome.Success,
                    "Failure" => JobOutcome.Failure(ErrorCode.LocalModelUnavailable),
                    _ => JobOutcome.Failure(ErrorCode.LocalModelUnavailable, retryable: true),
                };
            },
        };
        await using var fixture = new RunnerFixture(handler).Start();
        try
        {
            var id = await fixture.Runner.EnqueueAsync(TestHandler.DefaultKind, ProjectId.New(), new { }, null, Token);
            await handler.Started.Task.WaitAsync(TestLimits.Stuck, Token);
            var waiting = fixture.Runner.WaitAsync(id, Token);
            await fixture.Runner.RecoverAsync(Token);
            var interrupted = await waiting.WaitAsync(TestLimits.Stuck, Token);
            Assert.Equal(JobState.Interrupted, interrupted.State);
            Assert.Equal(1, interrupted.Attempt);
            Assert.Equal(JobState.Interrupted, (await fixture.Runner.WaitAsync(id, Token).WaitAsync(TestLimits.Stuck, Token)).State);
            await Assert.ThrowsAsync<DomainException>(() => fixture.Runner.ResumeAsync(id, Token));

            release.TrySetResult();
            // Wait for the real worker to drain, not just for the already interrupted job to be readable.
            await fixture.StopAsync();
            var persisted = (await fixture.Store.FindAsync(id, Token))!;
            Assert.Equal(JobState.Interrupted, persisted.State);
            Assert.Equal(interrupted.UpdatedUtc, persisted.UpdatedUtc);
            Assert.Equal(interrupted.ErrorCode, persisted.ErrorCode);
            Assert.Equal(1, persisted.Attempt);
            Assert.Equal(1, handler.Runs);
            Assert.Equal(["JobQueued", "JobRunning"], fixture.Store.Activity.Select(a => a.Kind));
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task Unexpected_handler_exception_fails_the_job_with_internal_error()
    {
        var handler = new TestHandler { Run = (_, _) => throw new InvalidOperationException("boom") };
        await using var fixture = new RunnerFixture(handler).Start();

        var id = await fixture.Runner.EnqueueAsync(TestHandler.DefaultKind, null, new { }, null, Token);
        var finished = await fixture.Runner.WaitAsync(id, Token).WaitAsync(TestLimits.Stuck, Token);

        Assert.Equal(JobState.Failed, finished.State);
        Assert.Equal(ErrorCode.InternalError.Code, finished.ErrorCode);
    }

    [Fact]
    public async Task Unknown_job_kind_is_rejected()
    {
        await using var fixture = new RunnerFixture(new TestHandler());

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            fixture.Runner.EnqueueAsync("no.such.kind", null, new { }, null, Token));
        Assert.Equal(ErrorCode.InvalidInput, error.Error);
    }

    [Fact]
    public async Task Waiting_on_a_finished_job_returns_immediately()
    {
        await using var fixture = new RunnerFixture(new TestHandler()).Start();
        var id = await fixture.Runner.EnqueueAsync(TestHandler.DefaultKind, null, new { }, null, Token);
        await fixture.Runner.WaitAsync(id, Token).WaitAsync(TestLimits.Stuck, Token);

        var again = await fixture.Runner.WaitAsync(id, Token).WaitAsync(TestLimits.Stuck, Token);

        Assert.Equal(JobState.Succeeded, again.State);
    }

    private sealed record Payload(int Value);
}
