using System.Collections.Concurrent;
using System.Reflection;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Application.Tests;

/// <summary>
/// In-memory job store that copies jobs on every read and write, like a database would,
/// so tests catch lost updates instead of hiding them behind shared references.
/// </summary>
internal sealed class FakeJobStore : IJobStore
{
    private static readonly MethodInfo Clone =
        typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private readonly ConcurrentDictionary<JobId, Job> _jobs = new();

    public ConcurrentQueue<ActivityEvent> Activity { get; } = new();

    public Task AddAsync(Job job, ActivityEvent? activity, CancellationToken cancellation) =>
        SaveAsync(job, activity, cancellation);

    public Task<Job?> FindAsync(JobId id, CancellationToken cancellation) =>
        Task.FromResult(_jobs.TryGetValue(id, out var job) ? Copy(job) : null);

    public Task SaveAsync(Job job, ActivityEvent? activity, CancellationToken cancellation)
    {
        _jobs[job.Id] = Copy(job);
        if (activity is not null)
        {
            Activity.Enqueue(activity);
        }

        return Task.CompletedTask;
    }

    public Task<bool> EndNextStepAsync(JobId id, JobNextStep result, ActivityEvent? activity, CancellationToken cancellation)
    {
        if (!_jobs.TryGetValue(id, out var saved) || saved.NextStep != JobNextStep.Pending)
        {
            return Task.FromResult(false);
        }

        var copy = Copy(saved);
        copy.EndNextStep(result);
        _jobs[id] = copy;
        if (activity is not null)
        {
            Activity.Enqueue(activity);
        }

        return Task.FromResult(true);
    }

    public Task<int> InterruptUnfinishedAsync(DateTimeOffset now, CancellationToken cancellation)
    {
        var count = 0;
        foreach (var job in _jobs.Values.Where(j => j.State is JobState.Queued or JobState.Admitted or JobState.Running))
        {
            var copy = Copy(job);
            copy.Interrupt(now);
            _jobs[copy.Id] = copy;
            count++;
        }

        foreach (var job in _jobs.Values.Where(j => j.NextStep == JobNextStep.Pending))
        {
            var copy = Copy(job);
            copy.EndNextStep(JobNextStep.Stopped);
            _jobs[copy.Id] = copy;
            if (JobActivity.NextStepStopped(copy, "RESTART", now) is { } activity)
            {
                Activity.Enqueue(activity);
            }
        }

        return Task.FromResult(count);
    }

    public void Put(Job job) => _jobs[job.Id] = Copy(job);

    private static Job Copy(Job job) => (Job)Clone.Invoke(job, null)!;
}

internal sealed class RecordingNotifier : IActivityNotifier
{
    public ConcurrentQueue<ProjectId> Notified { get; } = new();

    public Task NotifyAsync(ProjectId projectId, CancellationToken cancellation)
    {
        Notified.Enqueue(projectId);
        return Task.CompletedTask;
    }
}

/// <summary>A configurable handler for runner tests.</summary>
internal sealed class TestHandler(string kind = TestHandler.DefaultKind) : IJobHandler
{
    public const string DefaultKind = "test.job";

    public string Kind => kind;

    public int MaxAttempts { get; init; } = 1;

    public ErrorCode? RefuseWith { get; init; }

    public Func<JobContext, CancellationToken, Task<JobOutcome>> Run { get; init; } =
        (_, _) => Task.FromResult(JobOutcome.Success);

    /// <summary>When set, the job has a next step and this runs as that step.</summary>
    public Func<JobContext, CancellationToken, Task>? Next { get; init; }

    public int Runs;

    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool HasNextStep(JobContext job) => Next is not null;

    public Task AfterSucceededAsync(JobContext job, CancellationToken cancellation) => Next!(job, cancellation);

    public Task<ErrorCode?> AdmitAsync(JobContext job, CancellationToken cancellation) => Task.FromResult(RefuseWith);

    public Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        Interlocked.Increment(ref Runs);
        Started.TrySetResult();
        return Run(job, cancellation);
    }
}

internal sealed class RunnerFixture : IAsyncDisposable
{
    private readonly CancellationTokenSource _stopping = new();
    private Task? _running;

    public RunnerFixture(params IJobHandler[] handlers)
    {
        Runner = new JobRunner(Store, handlers, Notifier, TimeProvider.System, new JobRunnerOptions { Workers = 2 },
            NullLogger<JobRunner>.Instance);
    }

    public FakeJobStore Store { get; } = new();

    public RecordingNotifier Notifier { get; } = new();

    public JobRunner Runner { get; }

    public RunnerFixture Start()
    {
        _running = Runner.RunAsync(_stopping.Token);
        return this;
    }

    /// <summary>Simulates process shutdown and waits for workers to persist their final states.</summary>
    public async Task StopAsync()
    {
        await _stopping.CancelAsync();
        if (_running is not null)
        {
            await _running;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _stopping.Dispose();
    }
}
