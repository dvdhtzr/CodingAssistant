using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.Jobs;

public sealed class JobRunnerOptions
{
    /// <summary>Concurrent jobs. Inference capacity is limited separately by the inference scheduler.</summary>
    public int Workers { get; set; } = 4;
}

/// <summary>
/// The single durable background-job runner (ADR V2-001 §6.5). It owns admission, start,
/// cancellation, retry, interruption and completion for every job kind, persists each state
/// change with its activity event, and lets callers await completion without polling.
/// </summary>
public sealed partial class JobRunner(
    IJobStore store,
    IEnumerable<IJobHandler> handlers,
    IActivityNotifier notifier,
    TimeProvider clock,
    JobRunnerOptions options,
    ILogger<JobRunner> logger, ICoordinationJobCancellationFence? coordinationCancellation = null) : IJobQueue
{
    private readonly Dictionary<string, IJobHandler> _handlers = handlers.ToDictionary(h => h.Kind, StringComparer.Ordinal);
    private readonly Channel<JobId> _queue = Channel.CreateUnbounded<JobId>();
    private readonly ConcurrentDictionary<JobId, CancellationTokenSource> _running = new();
    private readonly ConcurrentDictionary<JobId, TaskCompletionSource<Job>> _waiters = new();

    // Serializes every load-transition-persist step, so an owner action (cancel, resume) and a
    // worker can never overwrite each other's state change. Handler work runs outside this lock.
    private readonly SemaphoreSlim _transitions = new(1, 1);

    /// <summary>Marks unfinished jobs from a previous process as Interrupted. Call before serving requests.</summary>
    public async Task RecoverAsync(CancellationToken cancellation)
    {
        await _transitions.WaitAsync(cancellation);
        try
        {
            var count = await store.InterruptUnfinishedAsync(clock.GetUtcNow(), cancellation);
            if (count > 0)
            {
                LogRecovered(count);
            }

            // Recovery is authoritative even if a previous worker still has an in-memory job.
            foreach (var id in _waiters.Keys)
            {
                if (await store.FindAsync(id, cancellation) is { State: JobState.Interrupted } interrupted)
                {
                    Complete(interrupted);
                }
            }
        }
        finally
        {
            _transitions.Release();
        }
    }

    /// <summary>Processes jobs until <paramref name="stopping"/> is cancelled.</summary>
    public Task RunAsync(CancellationToken stopping) =>
        Task.WhenAll(Enumerable.Range(0, Math.Max(1, options.Workers)).Select(_ => WorkAsync(stopping)));

    public async Task<JobId> EnqueueAsync<TPayload>(string kind, ProjectId? projectId, TPayload payload,
        Sha256Hex? binding, CancellationToken cancellation)
    {
        if (!_handlers.TryGetValue(kind, out var handler))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var json = JsonSerializer.Serialize(payload, JobPayload.Options);
        var job = Job.Create(kind, projectId, json, binding, handler.MaxAttempts, clock.GetUtcNow());
        await store.AddAsync(job, Activity(job), cancellation);
        await NotifyAsync(job);
        await _queue.Writer.WriteAsync(job.Id, cancellation);
        return job.Id;
    }

    /// <summary>Signals a job already committed atomically with its owning domain record.
    /// The queue is a notification, never the durable admission authority.</summary>
    internal async Task SchedulePersistedAsync(JobId id, CancellationToken cancellation)
    {
        var job = await store.FindAsync(id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (job.IsTerminal)
        {
            return;
        }

        if (!_handlers.ContainsKey(job.Kind) || job.State != JobState.Queued)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await NotifyAsync(job);
        await _queue.Writer.WriteAsync(id, cancellation);
    }

    public async Task CancelAsync(JobId id, CancellationToken cancellation)
    {
        await _transitions.WaitAsync(cancellation);
        try
        {
            // A cancellation signal cannot itself fence a concurrent artifact transaction.
            // For coordinated jobs persist the grant stop first, then signal.
            if (coordinationCancellation is not null)
            {
                try
                {
                    await coordinationCancellation.FenceCancellationAsync(id, cancellation);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    // A failed fence must not make a running job uncancellable.
                    LogFenceFailed(error, id.Value);
                }
            }

            if (_running.TryGetValue(id, out var running))
            {
                await running.CancelAsync(); // The worker records Cancelled when the handler stops.
                return;
            }

            var job = await store.FindAsync(id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            if (!job.IsTerminal)
            {
                job.Cancel(clock.GetUtcNow());
                await PersistAsync(job);
            }
        }
        finally
        {
            _transitions.Release();
        }
    }

    public async Task ResumeAsync(JobId id, CancellationToken cancellation)
    {
        await _transitions.WaitAsync(cancellation);
        try
        {
            var job = await store.FindAsync(id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            // An interrupted attempt may still be unwinding in this process. Do not let its
            // stale outcome race with an explicitly resumed attempt of the same job.
            if (_running.ContainsKey(id))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            // A repair has one admitted attempt. A restart never replays its inference,
            // including staged work whose intermediate source existed only in memory.
            if (job.Kind == CodingAssistant.Application.Coordination.CoordinationRepairJob.JobKind ||
                job.Kind == CodingAssistant.Application.Coordination.CoordinationPlanningJob.JobKind ||
                job.Kind == "engineering.repair" || job.Kind == "engineering.run" &&
                JsonSerializer.Deserialize<CodingAssistant.Application.Engineering.EngineeringRunJob>(job.PayloadJson,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)) is { } engineering &&
                (engineering.BoundedAdmissionSha256 is not null || engineering.KnowledgeGrant is not null ||
                    engineering.CoordinationAdmissionSha256 is not null) ||
                job.Kind is "review.lead" or "review.qa" &&
                JsonSerializer.Deserialize<CodingAssistant.Domain.Review.LeadReviewBinding>(job.PayloadJson,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)) is { } review &&
                (review.KnowledgeGrant is not null || review.CoordinationOrigin is not null))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            job.Resume(clock.GetUtcNow());
            await PersistAsync(job);
        }
        finally
        {
            _transitions.Release();
        }

        await _queue.Writer.WriteAsync(id, cancellation);
    }

    public async Task<Job> WaitAsync(JobId id, CancellationToken cancellation)
    {
        // Register before reading, so a completion between the read and the wait is not missed.
        var waiter = _waiters.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
        var current = await store.FindAsync(id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (current.IsTerminal || current.State == JobState.Interrupted)
        {
            Complete(current);
        }

        return await waiter.Task.WaitAsync(cancellation);
    }

    private async Task WorkAsync(CancellationToken stopping)
    {
        try
        {
            await foreach (var id in _queue.Reader.ReadAllAsync(stopping))
            {
                try
                {
                    await ProcessAsync(id, stopping);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !stopping.IsCancellationRequested)
                {
                    // For example, the job's project was deleted while it ran. Keep the worker alive.
                    LogProcessFailed(exception, id.Value);
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task ProcessAsync(JobId id, CancellationToken stopping)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var job = await ClaimAsync(id, cancellation);
        if (job is null)
        {
            return; // Cancelled or already handled while it was queued.
        }

        try
        {
            await RunHandlerAsync(job, _handlers[job.Kind], cancellation.Token);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            job.Interrupt(clock.GetUtcNow());
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            job.Cancel(clock.GetUtcNow());
        }
        catch (DomainException exception)
        {
            job.Fail(exception.Error, retryable: false, clock.GetUtcNow());
        }
        catch (Exception exception)
        {
            LogHandlerFailed(exception, job.Kind, job.Id.Value);
            job.Fail(ErrorCode.InternalError, retryable: false, clock.GetUtcNow());
        }

        if (!await PublishOutcomeAsync(job))
        {
            return; // Recovery or another durable stop superseded this worker. No retry or successor.
        }

        if (job.State == JobState.Queued)
        {
            await _queue.Writer.WriteAsync(job.Id, CancellationToken.None); // Retry.
        }
        else if (job.State == JobState.Succeeded && !stopping.IsCancellationRequested)
        {
            try
            {
                await _handlers[job.Kind].AfterSucceededAsync(Context(job), stopping);
            }
            catch (Exception error)
            {
                LogProcessFailed(error, job.Id.Value); // The committed result remains authoritative.
            }
        }
    }

    // Loads a queued job and registers its cancellation under the transition lock.
    private async Task<Job?> ClaimAsync(JobId id, CancellationTokenSource cancellation)
    {
        await _transitions.WaitAsync(CancellationToken.None);
        try
        {
            var job = await store.FindAsync(id, CancellationToken.None);
            if (job is null || job.State != JobState.Queued || _running.ContainsKey(id))
            {
                return null;
            }

            _running[id] = cancellation;
            return job;
        }
        finally
        {
            _transitions.Release();
        }
    }

    private async Task RunHandlerAsync(Job job, IJobHandler handler, CancellationToken cancellation)
    {
        var refused = await handler.AdmitAsync(Context(job), cancellation);
        if (refused is not null)
        {
            job.Fail(refused, retryable: false, clock.GetUtcNow());
            return;
        }

        if (!await TryStartAsync(job, cancellation))
        {
            return;
        }

        var outcome = await handler.RunAsync(Context(job), cancellation);
        if (outcome.Error is null)
        {
            job.Succeed(clock.GetUtcNow());
        }
        else
        {
            job.Fail(outcome.Error, outcome.Retryable, clock.GetUtcNow());
        }
    }

    // State changes are persisted even during shutdown, so they must not use the stopping token.
    private async Task PersistAsync(Job job)
    {
        await store.SaveAsync(job, Activity(job), CancellationToken.None);
        await NotifyAsync(job);
        if (job.IsTerminal || job.State == JobState.Interrupted)
        {
            Complete(job);
        }
    }

    private async Task NotifyAsync(Job job)
    {
        if (job.ProjectId is not { } project)
        {
            return;
        }

        try
        {
            await notifier.NotifyAsync(project, CancellationToken.None);
        }
        catch (Exception exception)
        {
            LogNotifyFailed(exception, job.Id.Value); // A missed hint is recovered by the client's next read.
        }
    }

    private void Complete(Job job)
    {
        if (_waiters.TryRemove(job.Id, out var waiter))
        {
            waiter.TrySetResult(job);
        }
    }

    private ActivityEvent? Activity(Job job) =>
        job.ProjectId is { } project
            ? ActivityEvent.Create(project, "Job" + job.State, clock.GetUtcNow(), new ActivityDetails(
                ReferenceType: "Job",
                ReferenceId: job.Id.Value,
                PayloadJson: JsonSerializer.Serialize(new { kind = job.Kind, attempt = job.Attempt, errorCode = job.ErrorCode })))
            : null;

    private static JobContext Context(Job job) =>
        new(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Marked {Count} unfinished job(s) Interrupted after restart")]
    private partial void LogRecovered(int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Job handler {Kind} failed for job {JobId}")]
    private partial void LogHandlerFailed(Exception exception, string kind, string jobId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {JobId} could not be processed or saved")]
    private partial void LogProcessFailed(Exception exception, string jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Coordination cancellation fence failed for job {JobId}; cancelling anyway")]
    private partial void LogFenceFailed(Exception exception, string jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Activity notification failed for job {JobId}")]
    private partial void LogNotifyFailed(Exception exception, string jobId);
}
