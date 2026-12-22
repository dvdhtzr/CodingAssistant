using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Jobs;

/// <summary>What a handler sees of the job it is running.</summary>
public sealed record JobContext(JobId Id, string Kind, ProjectId? ProjectId, int Attempt, string PayloadJson,
    string? BindingSha256)
{
    public T Payload<T>() =>
        JsonSerializer.Deserialize<T>(PayloadJson, JobPayload.Options) ?? throw new DomainException(ErrorCode.InvalidInput);
}

/// <summary>The result a handler reports. Exceptions are also handled, but outcomes are preferred.</summary>
public sealed record JobOutcome(ErrorCode? Error, bool Retryable)
{
    public static readonly JobOutcome Success = new(null, false);

    public static JobOutcome Failure(ErrorCode error, bool retryable = false) => new(error, retryable);
}

/// <summary>
/// Runs one kind of job. Handlers are registered in DI; the runner finds them by <see cref="Kind"/>.
/// </summary>
public interface IJobHandler
{
    string Kind { get; }

    /// <summary>Attempts allowed for retryable failures (1 = no retry).</summary>
    int MaxAttempts => 1;

    /// <summary>
    /// Re-validates authority and bindings immediately before work starts. Return an error
    /// to refuse the job; nothing may have side effects here.
    /// </summary>
    Task<ErrorCode?> AdmitAsync(JobContext job, CancellationToken cancellation) => Task.FromResult<ErrorCode?>(null);

    Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation);

    /// <summary>
    /// True if an owner may requeue this job after it was interrupted. Work with a single approved attempt answers no,
    /// so a restart never repeats its inference.
    /// </summary>
    bool MayResume(JobContext job) => true;

    /// <summary>
    /// True if this job starts an automatic step after it succeeds. The answer is saved with the success, and
    /// <see cref="AfterSucceededAsync"/> runs only when it is true.
    /// </summary>
    bool HasNextStep(JobContext job) => false;

    /// <summary>
    /// Runs the next step once, after durable success and outside transition locks. A failure cannot rewrite the
    /// completed job; it is recorded and shown to the owner. A step cut off by a restart is not run again.
    /// </summary>
    Task AfterSucceededAsync(JobContext job, CancellationToken cancellation) => Task.CompletedTask;
}

/// <summary>Enqueues, cancels, resumes and awaits jobs. Implemented by <see cref="JobRunner"/>.</summary>
public interface IJobQueue
{
    Task<JobId> EnqueueAsync<TPayload>(string kind, ProjectId? projectId, TPayload payload, Sha256Hex? binding,
        CancellationToken cancellation);

    Task CancelAsync(JobId id, CancellationToken cancellation);

    /// <summary>Requeues an interrupted job. Only for an explicit owner action; never automatic.</summary>
    Task ResumeAsync(JobId id, CancellationToken cancellation);

    /// <summary>Completes when the current attempt reaches a terminal or interrupted state. No polling.</summary>
    Task<Job> WaitAsync(JobId id, CancellationToken cancellation);
}

/// <summary>
/// Runs before a job is cancelled, so authority tied to the job is stopped first. A cancellation signal alone cannot
/// stop a transaction that is already saving the job's result.
/// </summary>
public interface IJobCancellationFence
{
    Task FenceCancellationAsync(JobId id, CancellationToken cancellation);
}

/// <summary>Durable job storage. Each call is its own transaction.</summary>
public interface IJobStore
{
    Task AddAsync(Job job, ActivityEvent? activity, CancellationToken cancellation);

    Task<Job?> FindAsync(JobId id, CancellationToken cancellation);

    /// <summary>Persists a state change and, when given, its activity event atomically.</summary>
    Task SaveAsync(Job job, ActivityEvent? activity, CancellationToken cancellation);

    /// <summary>Records how a pending next step ended, with its activity event. False if it had already ended.</summary>
    Task<bool> EndNextStepAsync(JobId id, JobNextStep result, ActivityEvent? activity, CancellationToken cancellation);

    /// <summary>
    /// Marks every Queued, Admitted or Running job Interrupted, and every pending next step Stopped with an activity
    /// event. Returns the number of interrupted jobs. Called once at startup.
    /// </summary>
    Task<int> InterruptUnfinishedAsync(DateTimeOffset now, CancellationToken cancellation);
}

/// <summary>Activity events about jobs. They carry identifiers and codes only.</summary>
public static class JobActivity
{
    /// <summary>Null for a job without a project, which has no history to write to.</summary>
    public static ActivityEvent? NextStepStopped(Job job, string reason, DateTimeOffset now) =>
        job.ProjectId is { } project
            ? ActivityEvent.Create(project, "JobNextStepStopped", now, new ActivityDetails(
                ReferenceType: "Job",
                ReferenceId: job.Id.Value,
                PayloadJson: JsonSerializer.Serialize(new { kind = job.Kind, reason })))
            : null;
}

internal static class JobPayload
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
