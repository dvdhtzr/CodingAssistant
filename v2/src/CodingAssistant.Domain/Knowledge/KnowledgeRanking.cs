using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

public sealed record EmbeddedKnowledgeChunk(KnowledgeChunk Chunk, string ModelDigest,
    IReadOnlyList<float> Vector);

public sealed record KnowledgeMatch(KnowledgeChunk Chunk, double Similarity);

/// <summary>Ranks only caller-supplied current, authorized chunks. Not an authorization mechanism.</summary>
public static class KnowledgeRanking
{
    public const int MaximumCandidates = 512;
    public const int MaximumDimensions = 4_096;
    public const int MaximumResults = 8;
    public const int MaximumContextCharacters = 4_800;

    public static IReadOnlyList<KnowledgeMatch> Rank(ProjectId projectId, string modelDigest,
        IReadOnlyList<float> query, IReadOnlyList<EmbeddedKnowledgeChunk> candidates,
        int limit = 4, int characterBudget = MaximumContextCharacters)
    {
        _ = ProjectId.Parse(projectId.Value);
        _ = Sha256Hex.Parse(modelDigest);
        if (candidates.Count > MaximumCandidates || limit is < 1 or > MaximumResults ||
            characterBudget is < 1 or > MaximumContextCharacters)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var queryNorm = Norm(query);
        var matches = new List<KnowledgeMatch>(candidates.Count);
        var seen = new HashSet<(string SourceId, string SourceSha256, int Offset)>();
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            var chunk = candidate.Chunk;
            if (chunk.ProjectId != projectId || candidate.ModelDigest != modelDigest ||
                !HexId.IsValid(chunk.SourceId) || !Sha256Hex.IsValid(chunk.SourceSha256) ||
                chunk.Offset < 0 || chunk.Text.Length is < 1 or > KnowledgeChunker.MaximumChunkCharacters ||
                chunk.Offset > KnowledgeChunker.MaximumSourceCharacters - chunk.Text.Length ||
                Sha256Hex.Of(chunk.Text).Value != chunk.TextSha256 ||
                candidate.Vector.Count != query.Count ||
                !seen.Add((chunk.SourceId, chunk.SourceSha256, chunk.Offset)) ||
                (versions.TryGetValue(chunk.SourceId, out var version) && version != chunk.SourceSha256))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            versions[chunk.SourceId] = chunk.SourceSha256;
            var candidateNorm = Norm(candidate.Vector);
            var dot = 0d;
            for (var i = 0; i < query.Count; i++)
            {
                dot += (double)query[i] * candidate.Vector[i];
            }

            var similarity = Math.Clamp(dot / (queryNorm * candidateNorm), -1d, 1d);
            if (similarity > 0)
            {
                matches.Add(new(chunk, similarity));
            }
        }

        var selected = new List<KnowledgeMatch>();
        var remaining = characterBudget;
        foreach (var match in matches.OrderByDescending(m => m.Similarity)
            .ThenBy(m => m.Chunk.SourceId, StringComparer.Ordinal).ThenBy(m => m.Chunk.Offset))
        {
            if (match.Chunk.Text.Length <= remaining)
            {
                selected.Add(match);
                remaining -= match.Chunk.Text.Length;
            }

            if (selected.Count == limit)
            {
                break;
            }
        }

        return selected.AsReadOnly();
    }

    private static double Norm(IReadOnlyList<float> vector)
    {
        if (vector.Count is < 1 or > MaximumDimensions)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var sum = 0d;
        foreach (var component in vector)
        {
            if (!float.IsFinite(component))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            sum += (double)component * component;
        }

        if (sum == 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return Math.Sqrt(sum);
    }
}
