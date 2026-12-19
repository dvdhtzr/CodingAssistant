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

    /// <summary>Runs after durable success, outside transition locks; failure cannot rewrite the completed job.</summary>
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

/// <summary>Durable job storage. Each call is its own transaction.</summary>
public interface IJobStore
{
    Task AddAsync(Job job, ActivityEvent? activity, CancellationToken cancellation);

    Task<Job?> FindAsync(JobId id, CancellationToken cancellation);

    /// <summary>Persists a state change and, when given, its activity event atomically.</summary>
    Task SaveAsync(Job job, ActivityEvent? activity, CancellationToken cancellation);

    /// <summary>True if the project has a Queued, Admitted or Running job.</summary>
    Task<bool> HasUnfinishedAsync(ProjectId projectId, CancellationToken cancellation);

    /// <summary>Marks every Queued, Admitted or Running job Interrupted. Called once at startup.</summary>
    Task<int> InterruptUnfinishedAsync(DateTimeOffset now, CancellationToken cancellation);
}

internal static class JobPayload
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
