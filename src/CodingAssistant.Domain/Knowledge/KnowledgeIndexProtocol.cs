using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

public enum KnowledgeIndexState
{
    None,
    Indexing,
    Published,
    Failed,
    Interrupted,
}

/// <summary>One exact accepted local embedding receipt; never source-write or execution authority.</summary>
public sealed record KnowledgeIndexEntry(int Offset, string TextSha256, string RequestId, string LeaseId,
    string VectorSha256, IReadOnlyList<float> Vector);

public sealed record ValidatedKnowledgeIndex(string Json, string Sha256);

public static class KnowledgeIndexProtocol
{
    public static string Confirmation(KnowledgeSourceVersion source, string requestId)
    {
        _ = HexId.Require(requestId);
        source.RequireCurrent(source.ApprovalSha256);
        return "INDEX KNOWLEDGE " + CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-index-v1",
            projectId = source.ProjectId.Value,
            source.SourceId,
            source.Version,
            source.ApprovalSha256,
            source.Model,
            source.ModelDigest,
            requestId,
        }).Value;
    }

    public static string ChunkRequestId(KnowledgeSourceVersion source, KnowledgeChunk chunk)
    {
        if (source.IndexRequestId is null || chunk.ProjectId != source.ProjectId ||
            chunk.SourceId != source.SourceId || chunk.SourceSha256 != source.SourceSha256)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-chunk-request-v1",
            projectId = source.ProjectId.Value,
            source.ApprovalSha256,
            source.IndexRequestId,
            chunk.Offset,
            chunk.TextSha256,
        }).Value[..HexId.Length];
    }

    public static string VectorHash(IReadOnlyList<float> vector)
    {
        if (vector.Count is < 1 or > KnowledgeRanking.MaximumDimensions ||
            vector.Any(v => !float.IsFinite(v)) || vector.All(v => v == 0))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return CanonicalJson.Hash(vector).Value;
    }

    public static ValidatedKnowledgeIndex Validate(KnowledgeSourceVersion source,
        IReadOnlyList<KnowledgeIndexEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var chunks = KnowledgeChunker.Split(source.ProjectId, source.SourceId, source.Text);
        if (entries.Count != chunks.Count || entries.Any(entry => entry is null ||
            entry.TextSha256 is null || entry.RequestId is null || entry.LeaseId is null ||
            entry.VectorSha256 is null || entry.Vector is null) ||
            entries.Select(e => e.LeaseId).Distinct(StringComparer.Ordinal).Count() != entries.Count)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var dimensions = entries[0].Vector.Count;
        for (var index = 0; index < chunks.Count; index++)
        {
            var chunk = chunks[index];
            var entry = entries[index];
            if (entry.Offset != chunk.Offset || entry.TextSha256 != chunk.TextSha256 ||
                entry.RequestId != ChunkRequestId(source, chunk) || !HexId.IsValid(entry.LeaseId) ||
                entry.Vector.Count != dimensions || entry.VectorSha256 != VectorHash(entry.Vector))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }
        }

        var json = JsonSerializer.Serialize(entries);
        return new(json, Sha256Hex.Of(json).Value);
    }

    public static IReadOnlyList<KnowledgeIndexEntry> Read(KnowledgeSourceVersion source, string json, string sha256)
    {
        if (Sha256Hex.Of(json).Value != sha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        try
        {
            var entries = JsonSerializer.Deserialize<KnowledgeIndexEntry[]>(json)
                ?? throw new DomainException(ErrorCode.SourceChanged);
            if (Validate(source, entries).Sha256 != sha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return Array.AsReadOnly(entries);
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
        catch (DomainException)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }
}
