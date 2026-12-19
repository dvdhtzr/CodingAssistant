using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

/// <summary>
/// One source save of a run (v1 <c>engineering_source_writes</c>): the run's source fingerprint before and after,
/// and the accepted inference that produced it when provenance could be proven. Written with every completion.
/// </summary>
public sealed class EngineeringSourceWrite
{
    // For EF Core materialization only.
    private EngineeringSourceWrite()
    {
        RunId = BeforeSourceSha256 = AfterSourceSha256 = "";
    }

    public long Sequence { get; private set; }

    public string RunId { get; private set; }

    public string BeforeSourceSha256 { get; private set; }

    public string AfterSourceSha256 { get; private set; }

    /// <summary>The accepted inference lease whose response produced this save, or null if unproven.</summary>
    public string? LeaseId { get; private set; }

    internal static EngineeringSourceWrite Record(string runId, string before, string after, string? leaseId) =>
        new() { RunId = runId, BeforeSourceSha256 = before, AfterSourceSha256 = after, LeaseId = leaseId };
}

/// <summary>
/// Binds one accepted Software Engineer inference to the exact source save it produced (v1
/// <c>engineering_source_provenance</c>): run, work item, plan, source before and after, and the change-set hash.
/// Evidence only; never an execution authorization.
/// </summary>
public sealed class EngineeringSourceProvenance
{
    // For EF Core materialization only.
    private EngineeringSourceProvenance()
    {
        LeaseId = RunId = WorkItemId = PlanSha256 = BeforeSourceSha256 = AfterSourceSha256 = ChangesSha256 = "";
    }

    public string LeaseId { get; private set; }

    public string RunId { get; private set; }

    public string WorkItemId { get; private set; }

    public string PlanSha256 { get; private set; }

    public string BeforeSourceSha256 { get; private set; }

    public string AfterSourceSha256 { get; private set; }

    public string ChangesSha256 { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    internal static EngineeringSourceProvenance Record(string leaseId, EngineeringRun run, string workItemId, string before,
        string after, string changesSha256, DateTimeOffset now) => new()
        {
            LeaseId = leaseId,
            RunId = run.Id,
            WorkItemId = workItemId,
            PlanSha256 = run.PlanSha256,
            BeforeSourceSha256 = before,
            AfterSourceSha256 = after,
            ChangesSha256 = changesSha256,
            CreatedUtc = now,
        };
}

public enum SourceInheritanceKind
{
    Resume,
    Repair,
}

/// <summary>
/// A run that started from another run's exact saved source (v1 <c>engineering_source_inheritance</c>). Lineage
/// evidence for later verification; historical runs without one cannot acquire it retrospectively.
/// </summary>
public sealed class EngineeringSourceInheritance
{
    // For EF Core materialization only.
    private EngineeringSourceInheritance()
    {
        RunId = ParentRunId = SourceSha256 = "";
    }

    public string RunId { get; private set; }

    public string ParentRunId { get; private set; }

    public string SourceSha256 { get; private set; }

    public SourceInheritanceKind Kind { get; private set; }

    internal static EngineeringSourceInheritance Record(string runId, string parentRunId, string sourceSha256,
        SourceInheritanceKind kind) =>
        new() { RunId = runId, ParentRunId = parentRunId, SourceSha256 = sourceSha256, Kind = kind };
}

/// <summary>
/// An accepted Software Engineer inference of the run, as the Inference module recorded it (read-only here).
/// </summary>
public sealed record AcceptedInference(string LeaseId, string ReferenceId, string Model, string? SourceSha256,
    string ModelDigest, string ResponseSha256);
