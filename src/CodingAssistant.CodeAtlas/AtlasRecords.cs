using CodingAssistant.Domain.Engineering;
namespace CodingAssistant.CodeAtlas;

// Ledger and import records shared by the drift checks, the run ledger (V5b) and repository imports (V5c).
// They carry file paths and hashes; only a replay frame's graph carries symbol names, never source text.
public sealed record AtlasSourceChange(string Path, string Kind, string Sha256);

public sealed record AtlasSourceEvent(
    string RunId, int Sequence, string WorkItemId, string SourceRevision,
    IReadOnlyList<AtlasSourceChange> Changes, string CreatedUtc,
    AtlasGraphDelta? GraphDelta = null);

public sealed record AtlasSourceEventPage(
    string RunId, int LastSequence, IReadOnlyList<AtlasSourceEvent> Events);

public sealed record AtlasReplaySummary(
    int Sequence, string WorkItemId, string SourceRevision, string CreatedUtc);

public sealed record AtlasReplayManifest(
    string RunId, IReadOnlyList<AtlasReplaySummary> Frames);

public sealed record AtlasReplayFrame(
    int Sequence, string WorkItemId, string SourceRevision, string CreatedUtc,
    AtlasSnapshot Graph);

public sealed record AtlasImportedRepository(
    string Id, string ProjectId, string RepositoryUrl, string CommitSha,
    string SourceRevision, string Coverage, int IndexedFiles,
    int ExcludedFiles, string CreatedUtc);

public sealed record AtlasImportedRepositoryGraph(
    AtlasImportedRepository Repository, AtlasSnapshot Graph);

/// <summary>What the source inspections need of a run (v1 passed the whole run snapshot): identity, state and files.</summary>
public sealed record SourceSnapshot(SourceSnapshotRun Job, IReadOnlyList<EngineeringSourceFile> Files);

/// <summary>The run identity and v1 state name ("Running", "Generated", "Failed" or "Interrupted").</summary>
public sealed record SourceSnapshotRun(string Id, string State);
