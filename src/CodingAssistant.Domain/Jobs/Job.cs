using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Jobs;

public enum JobState
{
    Queued,

    /// <summary>The handler re-validated authority and bindings; work may start.</summary>
    Admitted,
    Running,
    Succeeded,
    Failed,

    /// <summary>The process stopped while the job was in flight. Only an explicit resume requeues it.</summary>
    Interrupted,
    Cancelled,
}

/// <summary>
/// Progress of the automatic step a job starts after it succeeds. A step is recorded with the success itself, so a
/// restart or an error cannot lose it silently. A stopped step is never started again automatically.
/// </summary>
public enum JobNextStep
{
    Pending,
    Done,

    /// <summary>A restart or an error ended the step. The owner decides what happens next.</summary>
    Stopped,
}

/// <summary>
/// A durable unit of background work (ADR V2-001 §6.5). The job records what was
/// asked (kind, payload, binding hash) and how it ended; it never records model
/// output or source content.
/// </summary>
public sealed class Job
{
    public static readonly StateMachine<JobState> Transitions = new([
        (JobState.Queued, JobState.Admitted),
        (JobState.Queued, JobState.Failed),
        (JobState.Queued, JobState.Cancelled),
        (JobState.Queued, JobState.Interrupted),
        (JobState.Admitted, JobState.Running),
        (JobState.Admitted, JobState.Cancelled),
        (JobState.Admitted, JobState.Interrupted),
        (JobState.Running, JobState.Succeeded),
        (JobState.Running, JobState.Failed),
        (JobState.Running, JobState.Cancelled),
        (JobState.Running, JobState.Interrupted),
        (JobState.Running, JobState.Queued),
        (JobState.Interrupted, JobState.Queued),
        (JobState.Interrupted, JobState.Cancelled),
    ]);

    // For EF Core materialization only; properties are then set from the row.
    private Job()
    {
        Kind = "";
        PayloadJson = "";
    }

    private Job(JobId id, string kind, ProjectId? projectId, string payloadJson, string? bindingSha256,
        int maxAttempts, DateTimeOffset now)
    {
        Id = id;
        Kind = kind;
        ProjectId = projectId;
        PayloadJson = payloadJson;
        BindingSha256 = bindingSha256;
        MaxAttempts = maxAttempts;
        CreatedUtc = now;
        UpdatedUtc = now;
    }

    public JobId Id { get; private set; }

    public string Kind { get; private set; }

    public ProjectId? ProjectId { get; private set; }

    public string PayloadJson { get; private set; }

    public string? BindingSha256 { get; private set; }

    public JobState State { get; private set; } = JobState.Queued;

    /// <summary>Number of times the job has entered Running.</summary>
    public int Attempt { get; private set; }

    public int MaxAttempts { get; private set; }

    public string? ErrorCode { get; private set; }

    /// <summary>Null when the job starts nothing after it succeeds.</summary>
    public JobNextStep? NextStep { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset UpdatedUtc { get; private set; }

    public bool IsTerminal => Transitions.Terminal.Contains(State);

    public static Job Create(string kind, ProjectId? projectId, string payloadJson, Sha256Hex? binding,
        int maxAttempts, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(kind) || kind.Length > 100 || maxAttempts is < 1 or > 10)
        {
            throw new DomainException(Domain.ErrorCode.InvalidInput);
        }

        return new Job(JobId.New(), kind, projectId, payloadJson, binding?.Value, maxAttempts, now);
    }

    public void Admit(DateTimeOffset now) => MoveTo(JobState.Admitted, now);

    public void Start(DateTimeOffset now)
    {
        MoveTo(JobState.Running, now);
        Attempt++;
    }

    public void Succeed(DateTimeOffset now, bool hasNextStep = false)
    {
        MoveTo(JobState.Succeeded, now);
        NextStep = hasNextStep ? JobNextStep.Pending : null;
    }

    /// <summary>Records how the next step ended. Only a pending step can end, and only once.</summary>
    public void EndNextStep(JobNextStep result)
    {
        if (NextStep != JobNextStep.Pending || result == JobNextStep.Pending)
        {
            throw new DomainException(Domain.ErrorCode.InvalidState);
        }

        NextStep = result;
    }

    /// <summary>Records a failure; requeues instead when the failure is retryable and attempts remain.</summary>
    public void Fail(ErrorCode error, bool retryable, DateTimeOffset now)
    {
        ErrorCode = error.Code;
        MoveTo(retryable && State == JobState.Running && Attempt < MaxAttempts ? JobState.Queued : JobState.Failed, now);
    }

    public void Cancel(DateTimeOffset now) => MoveTo(JobState.Cancelled, now);

    public void Interrupt(DateTimeOffset now) => MoveTo(JobState.Interrupted, now);

    /// <summary>Explicit owner resume of interrupted work; never called automatically on restart.</summary>
    public void Resume(DateTimeOffset now)
    {
        MoveTo(JobState.Queued, now);
        ErrorCode = null;
    }

    private void MoveTo(JobState next, DateTimeOffset now)
    {
        State = Transitions.Move(State, next);
        UpdatedUtc = now;
    }
}
