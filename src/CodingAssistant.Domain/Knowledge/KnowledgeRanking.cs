using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

public sealed record EmbeddedKnowledgeChunk(KnowledgeChunk Chunk, string ModelDigest,
    IReadOnlyList<float> Vector, KnowledgeRankingMetadata? Metadata = null);

public sealed record KnowledgeRankingMetadata(DocumentationLanguage Language, string Version,
    DocumentationAuthority Authority, DocumentationFramework? Framework = null,
    string? FrameworkVersion = null);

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
        => RankHybrid(projectId, modelDigest, query, "", candidates, limit, characterBudget);

    /// <summary>Deterministic hybrid ranking: vector and lexical lists are fused by reciprocal rank.</summary>
    public static IReadOnlyList<KnowledgeMatch> RankHybrid(ProjectId projectId, string modelDigest,
        IReadOnlyList<float> query, string queryText, IReadOnlyList<EmbeddedKnowledgeChunk> candidates,
        int limit = 4, int characterBudget = MaximumContextCharacters,
        DocumentationLanguage? language = null, string? version = null, DocumentationAuthority? authority = null,
        DocumentationFramework? framework = null, string? frameworkVersion = null)
    {
        _ = ProjectId.Parse(projectId.Value);
        _ = Sha256Hex.Parse(modelDigest);
        if (candidates.Count > MaximumCandidates || limit is < 1 or > MaximumResults ||
            characterBudget is < 1 or > MaximumContextCharacters)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var queryNorm = Norm(query);
        if ((language is null) != (version is null))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
        if (language is { } expectedLanguage)
            _ = DocumentationVersion.Require(expectedLanguage, version);
        if (authority is { } expectedAuthority)
            _ = DocumentationTrust.Require(expectedAuthority);
        if ((framework is null) != (frameworkVersion is null))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (framework is { } expectedFrameworkValue)
        {
            _ = new ProjectFrameworkTarget(expectedFrameworkValue, frameworkVersion!).Require();
            if (language is null || language != ProjectFrameworkTarget.LanguageFor(expectedFrameworkValue))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }
        }

        var vectorMatches = new List<KnowledgeMatch>(candidates.Count);
        var eligible = new HashSet<string>(StringComparer.Ordinal);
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
                (versions.TryGetValue(chunk.SourceId, out var sourceSha) && sourceSha != chunk.SourceSha256))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            if ((language is { } expected && (candidate.Metadata is null ||
                    candidate.Metadata.Language != expected ||
                    DocumentationVersion.Compare(expected, candidate.Metadata.Version, version) != 0)) ||
                (authority is { } requiredAuthority &&
                    (candidate.Metadata is null || candidate.Metadata.Authority != requiredAuthority)) ||
                (framework is { } expectedFramework && (candidate.Metadata is null ||
                    candidate.Metadata.Framework != expectedFramework ||
                    candidate.Metadata.FrameworkVersion != frameworkVersion)) ||
                (framework is null && candidate.Metadata?.Framework is not null))
            {
                continue;
            }

            eligible.Add(Key(chunk));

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
                vectorMatches.Add(new(chunk, similarity));
            }
        }

        if (queryText is null || queryText.Length > 2_000)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var lexicalTerms = Terms(queryText);
        var lexicalMatches = candidates.Where(candidate => eligible.Contains(Key(candidate.Chunk))).Select(candidate =>
        {
            var terms = Terms(candidate.Chunk.Text);
            var overlap = lexicalTerms.Count(term => terms.Contains(term));
            return (candidate.Chunk, score: lexicalTerms.Count == 0 ? 0d : (double)overlap / lexicalTerms.Count);
        }).Where(match => match.score > 0)
            .OrderByDescending(match => match.score)
            .ThenBy(match => match.Chunk.SourceId, StringComparer.Ordinal)
            .ThenBy(match => match.Chunk.Offset)
            .ToArray();

        var vectorOrder = vectorMatches.OrderByDescending(m => m.Similarity)
            .ThenBy(m => m.Chunk.SourceId, StringComparer.Ordinal).ThenBy(m => m.Chunk.Offset).ToArray();
        var vectorRanks = vectorOrder.Select((match, index) => (match.Chunk, rank: index + 1))
            .ToDictionary(x => Key(x.Chunk), x => x.rank);
        var lexicalRanks = lexicalMatches.Select((match, index) => (match.Chunk, rank: index + 1))
            .ToDictionary(x => Key(x.Chunk), x => x.rank);
        var matches = candidates.Where(candidate => vectorRanks.ContainsKey(Key(candidate.Chunk)) ||
                lexicalRanks.ContainsKey(Key(candidate.Chunk)))
            .Select(candidate => new KnowledgeMatch(candidate.Chunk,
                (vectorRanks.TryGetValue(Key(candidate.Chunk), out var vectorRank) ? 1d / (60 + vectorRank) : 0d) +
                (lexicalRanks.TryGetValue(Key(candidate.Chunk), out var lexicalRank) ? 1d / (60 + lexicalRank) : 0d)))
            .OrderByDescending(match => match.Similarity)
            .ThenBy(match => match.Chunk.SourceId, StringComparer.Ordinal)
            .ThenBy(match => match.Chunk.Offset)
            .ToArray();

        var selected = new List<KnowledgeMatch>();
        var remaining = characterBudget;
        var selectedSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var match in matches.Where(match => selectedSources.Add(match.Chunk.SourceId)))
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

        foreach (var match in matches.Where(match => !selected.Contains(match)))
        {
            if (selected.Count == limit)
                break;
            if (match.Chunk.Text.Length <= remaining)
            {
                selected.Add(match);
                remaining -= match.Chunk.Text.Length;
            }
        }

        return selected.AsReadOnly();
    }

    private static string Key(KnowledgeChunk chunk) => chunk.SourceId + ":" + chunk.Offset;

    private static HashSet<string> Terms(string text)
    {
        var terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var word = i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_');
            if (word && start < 0)
                start = i;
            else if (!word && start >= 0)
            {
                if (i - start > 0)
                    AddNormalized(terms, text[start..i]);
                start = -1;
            }
        }
        return terms;
    }

    private static void AddNormalized(HashSet<string> terms, string value)
    {
        terms.Add(value);
        var start = 0;
        for (var i = 1; i < value.Length; i++)
        {
            if (char.IsUpper(value[i]) && !char.IsUpper(value[i - 1]))
            {
                terms.Add(value[start..i]);
                start = i;
            }
        }
        if (start > 0)
            terms.Add(value[start..]);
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
