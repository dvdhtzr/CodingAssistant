using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.CodeAtlas;

/// <summary>
/// Computes one atlas ledger entry for a committed source change (v1 <c>EngineeringAtlasLedger.Append</c>):
/// the changed paths and hashes, the source revision, and, when both graphs index cleanly, the graph delta and
/// the new graph. An indexing failure never blocks the source save; the file ledger stays authoritative.
/// </summary>
public sealed partial class AtlasLedger(ILogger<AtlasLedger> logger) : IAtlasLedger
{
    public AtlasLedgerEntry? Next(string runId, int sequence, string workItemId, IReadOnlyList<EngineeringSourceFile> before,
        IReadOnlyList<EngineeringSourceFile> after, DateTimeOffset now)
    {
        var beforeHashes = before.ToDictionary(f => f.Path, f => f.Sha256, StringComparer.OrdinalIgnoreCase);
        var afterHashes = after.ToDictionary(f => f.Path, f => f.Sha256, StringComparer.OrdinalIgnoreCase);
        var changes = new List<AtlasSourceChange>();
        foreach (var entry in afterHashes.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (!beforeHashes.TryGetValue(entry.Key, out var hash))
            {
                changes.Add(new(entry.Key, "Added", entry.Value));
            }
            else if (hash != entry.Value)
            {
                changes.Add(new(entry.Key, "Modified", entry.Value));
            }
        }

        changes.AddRange(beforeHashes.OrderBy(f => f.Key, StringComparer.Ordinal)
            .Where(entry => !afterHashes.ContainsKey(entry.Key))
            .Select(entry => new AtlasSourceChange(entry.Key, "Removed", entry.Value)));
        if (changes.Count == 0)
        {
            return null;
        }

        // The same revision recipe as CodeAtlasIndexer.Index: SHA-256 of "path|SHA-256(content)" lines in ordinal order.
        var revision = Sha256Hex.Of(string.Join("\n", afterHashes.OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => f.Key + "|" + f.Value))).Value;
        var previous = TryIndex(runId, before);
        var current = TryIndex(runId, after);
        string? delta = null;
        string? graph = null;
        if (current is not null && current.SourceRevision == revision)
        {
            graph = JsonSerializer.Serialize(current);
            if (previous is not null)
            {
                delta = JsonSerializer.Serialize(CodeAtlasDiff.Between(previous, current,
                    changes.Where(c => c.Kind == "Modified").Select(c => c.Path)));
            }
        }

        return AtlasLedgerEntry.Create(runId, sequence, workItemId, revision, JsonSerializer.Serialize(changes), delta, graph, now);
    }

    /// <summary>The page shape of v1's ledger cursor.</summary>
    public static AtlasSourceEventPage Page(string runId, int last, IReadOnlyList<AtlasLedgerEntry> entries) =>
        new(runId, last, [.. entries.Select(e => new AtlasSourceEvent(runId, e.Sequence, e.WorkItemId, e.SourceRevision,
            JsonSerializer.Deserialize<AtlasSourceChange[]>(e.ChangesJson) ?? [], e.CreatedUtc.UtcDateTime.ToString("O"),
            e.DeltaJson is null ? null : JsonSerializer.Deserialize<AtlasGraphDelta>(e.DeltaJson)))]);

    /// <summary>A retained graph checkpoint, checked against its recorded run and revision (v1 <c>Replay</c>).</summary>
    public static AtlasReplayFrame Frame(string runId, AtlasLedgerEntry entry)
    {
        AtlasSnapshot? graph;
        try
        {
            graph = entry.GraphJson is null ? null : JsonSerializer.Deserialize<AtlasSnapshot>(entry.GraphJson);
        }
        catch (JsonException exception)
        {
            throw new DomainException(ErrorCode.AtlasSnapshotCorrupt, exception);
        }

        return graph is not null && graph.RunId == runId && graph.SourceRevision == entry.SourceRevision
            ? new AtlasReplayFrame(entry.Sequence, entry.WorkItemId, entry.SourceRevision, entry.CreatedUtc.UtcDateTime.ToString("O"), graph)
            : throw new DomainException(ErrorCode.AtlasSnapshotCorrupt);
    }

    private AtlasSnapshot? TryIndex(string runId, IReadOnlyList<EngineeringSourceFile> files)
    {
        try
        {
            return CodeAtlasIndexer.Index(runId, files);
        }
        catch (Exception exception)
        {
            LogIndexFailed(runId, DomainException.CauseOf(exception));
            return null; // Indexing must never prevent saving authorized source.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The source of run {RunId} could not be indexed: {Cause}")]
    private partial void LogIndexFailed(string runId, string cause);
}
