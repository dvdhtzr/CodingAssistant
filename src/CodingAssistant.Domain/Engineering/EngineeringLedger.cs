using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

public enum EngineeringMessageKind
{
    TaskAssignment,
    TaskCompleted,
}

/// <summary>
/// A host-observed communication receipt (v1 <c>engineering_messages</c>), saved with the assignment
/// transition it records. Identities come from the host, never from a model or caller. Not a permission.
/// </summary>
public sealed class EngineeringMessage
{
    // For EF Core materialization only.
    private EngineeringMessage()
    {
        RunId = WorkItemId = PlanSha256 = SpecificationSha256 = ArchitectureSha256 = SourceSha256 = "";
    }

    public long Sequence { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public string RunId { get; private set; }

    public string WorkItemId { get; private set; }

    public EngineeringMessageKind Kind { get; private set; }

    public AgentRole From { get; private set; }

    public AgentRole To { get; private set; }

    public int PlanRevision { get; private set; }

    public string PlanSha256 { get; private set; }

    public int SpecificationVersion { get; private set; }

    public string SpecificationSha256 { get; private set; }

    public string ArchitectureSha256 { get; private set; }

    /// <summary>The run's source fingerprint at the time of the message.</summary>
    public string SourceSha256 { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    internal static EngineeringMessage Record(EngineeringRun run, string workItemId, bool completed, string sourceSha256,
        DateTimeOffset now)
    {
        var (from, to) = completed
            ? (AgentRole.SoftwareEngineer, AgentRole.TechnicalLead)
            : (AgentRole.TechnicalLead, AgentRole.SoftwareEngineer);
        AgentCapabilities.Require(from, completed ? AgentCapability.WriteSource : AgentCapability.ScheduleWork);
        AgentCapabilities.Require(from, AgentCapability.SendMessage);
        return new EngineeringMessage
        {
            ProjectId = run.ProjectId,
            RunId = run.Id,
            WorkItemId = workItemId,
            Kind = completed ? EngineeringMessageKind.TaskCompleted : EngineeringMessageKind.TaskAssignment,
            From = from,
            To = to,
            PlanRevision = run.PlanRevision,
            PlanSha256 = run.PlanSha256,
            SpecificationVersion = run.SpecificationVersion,
            SpecificationSha256 = run.SpecificationSha256,
            ArchitectureSha256 = run.ArchitectureSha256,
            SourceSha256 = sourceSha256,
            CreatedUtc = now,
        };
    }
}

/// <summary>
/// One committed source change of a run (v1 <c>engineering_atlas_events</c>, graph deltas and snapshots in one
/// row). Changes carry paths and hashes only; the graph carries symbol names, never source text. Only the
/// most recent <see cref="RetainedGraphs"/> graphs are kept.
/// </summary>
public sealed class AtlasLedgerEntry
{
    public const int RetainedGraphs = 64;

    public const int MaxGraphBytes = 4_000_000;

    // For EF Core materialization only.
    private AtlasLedgerEntry()
    {
        RunId = WorkItemId = SourceRevision = ChangesJson = "";
    }

    public string RunId { get; private set; }

    public int Sequence { get; private set; }

    public string WorkItemId { get; private set; }

    public string SourceRevision { get; private set; }

    public string ChangesJson { get; private set; }

    public string? DeltaJson { get; private set; }

    public string? GraphJson { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public static AtlasLedgerEntry Create(string runId, int sequence, string workItemId, string sourceRevision,
        string changesJson, string? deltaJson, string? graphJson, DateTimeOffset now) => new()
        {
            RunId = runId,
            Sequence = sequence,
            WorkItemId = workItemId,
            SourceRevision = sourceRevision,
            ChangesJson = changesJson,
            DeltaJson = deltaJson,
            GraphJson = graphJson is not null && System.Text.Encoding.UTF8.GetByteCount(graphJson) <= MaxGraphBytes ? graphJson : null,
            CreatedUtc = now,
        };

    internal void DropGraph() => GraphJson = null;
}
