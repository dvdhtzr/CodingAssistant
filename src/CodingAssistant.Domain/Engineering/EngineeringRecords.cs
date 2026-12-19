using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

/// <summary>One complete file replacement proposed by the Software Engineer.</summary>
public sealed record EngineeringFileChange(string Path, string Purpose, string Content);

/// <summary>A validated Software Engineer response: summary, 1-3 complete files and notes for QA.</summary>
public sealed record EngineeringChangeSet(string Summary, IReadOnlyList<EngineeringFileChange> Files,
    IReadOnlyList<string> VerificationNotes);

public enum EngineeringRunStatus
{
    Running,
    Generated,
    Failed,
    Interrupted,
}

public enum EngineeringTaskStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Interrupted,
}

/// <summary>
/// One source-only engineering run (v1 <c>engineering_runs</c>), bound to the exact approved plan,
/// specification and architecture. It never executes, compiles or tests anything.
/// </summary>
public sealed class EngineeringRun
{
    // For EF Core materialization only.
    private EngineeringRun()
    {
        Id = PlanSha256 = SpecificationSha256 = ArchitectureSha256 = Model = Phase = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public int PlanRevision { get; private set; }

    public string PlanSha256 { get; private set; }

    public int SpecificationVersion { get; private set; }

    public string SpecificationSha256 { get; private set; }

    public string ArchitectureSha256 { get; private set; }

    public string Model { get; private set; }

    public EngineeringRunStatus Status { get; private set; }

    public string Phase { get; private set; }

    /// <summary>The repair strategy this run was admitted under; Primary for every non-repair run.</summary>
    public string Strategy { get; private set; } = "Primary";

    public string? ErrorCode { get; private set; }

    /// <summary>The durable job executing this run, once enqueued.</summary>
    public JobId? JobId { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset UpdatedUtc { get; private set; }

    internal static EngineeringRun Create(ProjectId projectId, int planRevision, string planSha256, int specificationVersion,
        string specificationSha256, string architectureSha256, string model, DateTimeOffset now, string phase = "Queued",
        string strategy = "Primary") => new()
        {
            Id = HexId.New(),
            ProjectId = projectId,
            PlanRevision = planRevision,
            PlanSha256 = planSha256,
            SpecificationVersion = specificationVersion,
            SpecificationSha256 = specificationSha256,
            ArchitectureSha256 = architectureSha256,
            Model = model,
            Status = EngineeringRunStatus.Running,
            Phase = phase,
            Strategy = strategy,
            CreatedUtc = now,
            UpdatedUtc = now,
        };

    internal void AttachJob(JobId jobId) => JobId = jobId;

    internal void Move(EngineeringRunStatus status, string phase, string? error, DateTimeOffset now)
    {
        Status = status;
        Phase = phase;
        ErrorCode = error;
        UpdatedUtc = now;
    }

    internal void SetPhase(string phase, DateTimeOffset now)
    {
        Phase = phase;
        UpdatedUtc = now;
    }
}

/// <summary>One approved Technical Lead task assigned within a run.</summary>
public sealed class EngineeringRunTask
{
    // For EF Core materialization only.
    private EngineeringRunTask()
    {
        RunId = WorkItemId = Title = "";
    }

    public string RunId { get; private set; }

    public string WorkItemId { get; private set; }

    public int Ordinal { get; private set; }

    public string Title { get; private set; }

    public EngineeringTaskStatus Status { get; internal set; }

    public string? Summary { get; internal set; }

    public DateTimeOffset? StartedUtc { get; internal set; }

    public DateTimeOffset? CompletedUtc { get; internal set; }

    internal static EngineeringRunTask Pending(string runId, string workItemId, int ordinal, string title) =>
        new() { RunId = runId, WorkItemId = workItemId, Ordinal = ordinal, Title = title, Status = EngineeringTaskStatus.Pending };

    /// <summary>A completed task carried into a resumed run, keeping its summary and times.</summary>
    internal static EngineeringRunTask Carried(string runId, EngineeringRunTask prior) => new()
    {
        RunId = runId,
        WorkItemId = prior.WorkItemId,
        Ordinal = prior.Ordinal,
        Title = prior.Title,
        Status = EngineeringTaskStatus.Completed,
        Summary = prior.Summary,
        StartedUtc = prior.StartedUtc,
        CompletedUtc = prior.CompletedUtc,
    };
}

/// <summary>One host-written run receipt. Details are bounded, single-line and never model text.</summary>
public sealed class EngineeringRunEvent
{
    // For EF Core materialization only.
    private EngineeringRunEvent()
    {
        RunId = Kind = Detail = "";
    }

    public string RunId { get; private set; }

    public int Sequence { get; private set; }

    public string Kind { get; private set; }

    public string Detail { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    internal static EngineeringRunEvent Create(string runId, int sequence, string kind, string detail, DateTimeOffset now) =>
        detail.Length is >= 1 and <= 180 && !detail.Any(char.IsControl)
            ? new() { RunId = runId, Sequence = sequence, Kind = kind, Detail = detail, CreatedUtc = now }
            : throw new DomainException(Domain.ErrorCode.InvalidState);
}

/// <summary>The latest complete content of one path in a run. Paths compare case-insensitively.</summary>
public sealed class EngineeringRunFile
{
    // For EF Core materialization only.
    private EngineeringRunFile()
    {
        RunId = Path = Purpose = Content = Sha256 = WorkItemId = "";
    }

    public string RunId { get; private set; }

    public string Path { get; private set; }

    public string Purpose { get; private set; }

    public string Content { get; private set; }

    public string Sha256 { get; private set; }

    public string WorkItemId { get; private set; }

    public DateTimeOffset UpdatedUtc { get; private set; }

    public EngineeringSourceFile AsSource() =>
        new(Path, Purpose, Content, Sha256, WorkItemId, UpdatedUtc.UtcDateTime.ToString("O"));

    internal static EngineeringRunFile Create(string runId, EngineeringFileChange change, string workItemId, DateTimeOffset now) =>
        new()
        {
            RunId = runId,
            Path = change.Path,
            Purpose = change.Purpose,
            Content = change.Content,
            Sha256 = Sha256Hex.Of(change.Content).Value,
            WorkItemId = workItemId,
            UpdatedUtc = now,
        };

    /// <summary>The exact saved file, copied into a resumed run.</summary>
    internal EngineeringRunFile CopyTo(string runId) => new()
    {
        RunId = runId,
        Path = Path,
        Purpose = Purpose,
        Content = Content,
        Sha256 = Sha256,
        WorkItemId = WorkItemId,
        UpdatedUtc = UpdatedUtc,
    };

    internal void Replace(EngineeringFileChange change, string workItemId, DateTimeOffset now)
    {
        Purpose = change.Purpose;
        Content = change.Content;
        Sha256 = Sha256Hex.Of(change.Content).Value;
        WorkItemId = workItemId;
        UpdatedUtc = now;
    }
}
