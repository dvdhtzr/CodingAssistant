using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class KnowledgeTests
{
    private static readonly ProjectId Project = ProjectId.New();
    private static readonly string Source = HexId.New();
    private static readonly string Digest = Sha256Hex.Of("embedding-model").Value;

    private static EmbeddedKnowledgeChunk Embed(string text, float[] vector, string? sourceId = null) =>
        new(KnowledgeChunker.Split(Project, sourceId ?? HexId.New(), text).Single(), Digest, vector);

    [Fact]
    public void Chunks_reconstruct_exact_unicode_source_and_bind_provenance()
    {
        var text = new string('a', 1199) + "\U0001F642\r\n" + new string('b', 1500);
        var chunks = KnowledgeChunker.Split(Project, Source, text);
        Assert.Equal(text, string.Concat(chunks.Select(c => c.Text)));
        Assert.Equal(chunks, KnowledgeChunker.Split(Project, Source, text));
        var offset = 0;
        foreach (var chunk in chunks)
        {
            Assert.Equal(Project, chunk.ProjectId);
            Assert.Equal(Source, chunk.SourceId);
            Assert.Equal(Sha256Hex.Of(text).Value, chunk.SourceSha256);
            Assert.Equal(offset, chunk.Offset);
            Assert.Equal(Sha256Hex.Of(chunk.Text).Value, chunk.TextSha256);
            Assert.InRange(chunk.Text.Length, 1, KnowledgeChunker.MaximumChunkCharacters);
            Assert.False(char.IsHighSurrogate(chunk.Text[^1]));
            offset += chunk.Text.Length;
        }

        Assert.NotEqual(chunks[0].SourceSha256, KnowledgeChunker.Split(Project, Source, text + "!")[0].SourceSha256);
    }

    [Fact]
    public void Chunk_projection_refuses_empty_oversized_or_invalid_unicode_sources()
    {
        Assert.Throws<DomainException>(() => KnowledgeChunker.Split(Project, Source, " "));
        Assert.Throws<DomainException>(() => KnowledgeChunker.Split(Project, Source,
            new string('a', KnowledgeChunker.MaximumSourceCharacters + 1)));
        Assert.Throws<DomainException>(() => KnowledgeChunker.Split(Project, Source, "\uD800"));
    }

    [Fact]
    public void Ranking_is_relevant_deterministic_and_bounded()
    {
        var first = Embed("requirements", [1f, 0f], new string('a', 32));
        var tied = Embed("architecture", [1f, 0f], new string('b', 32));
        var weaker = Embed("notes", [1f, 1f]);
        var negative = Embed("unrelated", [-1f, 0f]);
        var matches = KnowledgeRanking.Rank(Project, Digest, [1f, 0f],
            [negative, weaker, tied, first], limit: 2);
        Assert.Equal(new[] { first.Chunk, tied.Chunk }, matches.Select(m => m.Chunk));
        Assert.Equal(matches, KnowledgeRanking.Rank(Project, Digest, [1f, 0f], [first, tied, weaker, negative], limit: 2));
        Assert.Empty(KnowledgeRanking.Rank(Project, Digest, [1f, 0f], [negative]));
        Assert.Single(KnowledgeRanking.Rank(Project, Digest, [1f, 0f], [first, tied], characterBudget: 12));
    }

    [Fact]
    public void Ranking_refuses_foreign_project_wrong_model_and_tampered_or_mixed_versions()
    {
        var candidate = Embed("requirements", [1f, 0f], Source);
        var other = candidate with { Chunk = candidate.Chunk with { ProjectId = ProjectId.New() } };
        var tampered = candidate with { Chunk = candidate.Chunk with { Text = "changed" } };
        var stale = Embed("older requirements", [1f, 0f], Source);
        Assert.Throws<DomainException>(() => KnowledgeRanking.Rank(Project, Digest, [1f, 0f], [other]));
        Assert.Throws<DomainException>(() => KnowledgeRanking.Rank(Project, Digest, [1f, 0f],
            [candidate with { ModelDigest = Sha256Hex.Of("other").Value }]));
        Assert.Throws<DomainException>(() => KnowledgeRanking.Rank(Project, Digest, [1f, 0f], [tampered]));
        Assert.Throws<DomainException>(() => KnowledgeRanking.Rank(Project, Digest, [1f, 0f], [candidate, stale]));
        Assert.Throws<DomainException>(() => KnowledgeRanking.Rank(Project, Digest, [1f, 0f], [candidate, candidate]));
    }

    [Fact]
    public void Ranking_refuses_invalid_vector_shapes_and_values()
    {
        var candidate = Embed("requirements", [1f, 0f]);
        Assert.Throws<DomainException>(() => KnowledgeRanking.Rank(Project, Digest, [1f], [candidate]));
        Assert.Throws<DomainException>(() => KnowledgeRanking.Rank(Project, Digest, [0f, 0f], [candidate]));
        Assert.Throws<DomainException>(() => KnowledgeRanking.Rank(Project, Digest, [float.NaN, 1f], [candidate]));
        Assert.Throws<DomainException>(() => KnowledgeRanking.Rank(Project, Digest, [1f, 0f],
            [candidate with { Vector = [float.PositiveInfinity, 1f] }]));
    }

    [Fact]
    public void Hybrid_ranking_preserves_exact_identifiers_and_is_deterministic()
    {
        var identifier = Embed("ConfigureHttpClient timeout policy", [0.2f, 0.98f], new string('a', 32));
        var semantic = Embed("Network request configuration", [1f, 0f], new string('b', 32));
        var first = KnowledgeRanking.RankHybrid(Project, Digest, [1f, 0f], "ConfigureHttpClient",
            [semantic, identifier], limit: 1);
        var second = KnowledgeRanking.RankHybrid(Project, Digest, [1f, 0f], "ConfigureHttpClient",
            [identifier, semantic], limit: 1);
        Assert.Equal(identifier.Chunk, Assert.Single(first).Chunk);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Hybrid_ranking_normalizes_identifiers_and_prefers_source_diversity()
    {
        var first = Embed("ConfigureHttpClient timeout", [1f, 0f], new string('a', 32));
        var other = Embed("HTTP client policy", [0.99f, 0.01f], new string('b', 32));
        var result = KnowledgeRanking.RankHybrid(Project, Digest, [1f, 0f], "configure http client",
            [first, other], limit: 2);
        Assert.Equal(2, result.Count);
        Assert.Equal(new[] { new string('a', 32), new string('b', 32) }, result.Select(x => x.Chunk.SourceId));
    }

    [Fact]
    public void Hybrid_ranking_refuses_missing_or_mismatched_language_version_and_authority()
    {
        var candidate = Embed("Rust ownership", [1f, 0f], new string('c', 32));
        Assert.Empty(KnowledgeRanking.RankHybrid(Project, Digest, [1f, 0f], "ownership", [candidate],
            language: DocumentationLanguage.Rust, version: "1.83.0"));
        var tagged = candidate with
        {
            Metadata = new KnowledgeRankingMetadata(DocumentationLanguage.Rust, "1.83.0",
                DocumentationAuthority.NormativeReference),
        };
        Assert.Single(KnowledgeRanking.RankHybrid(Project, Digest, [1f, 0f], "ownership", [tagged],
            language: DocumentationLanguage.Rust, version: "1.83.0",
            authority: DocumentationAuthority.NormativeReference));
        Assert.Empty(KnowledgeRanking.RankHybrid(Project, Digest, [1f, 0f], "ownership", [tagged],
            language: DocumentationLanguage.Python, version: "3.13"));
    }

    [Fact]
    public void Hybrid_ranking_filters_wrong_version_and_authority_even_when_only_one_is_requested()
    {
        var old = Embed("Rust ownership before edition", [1f, 0f], new string('a', 32)) with
        {
            Metadata = new KnowledgeRankingMetadata(DocumentationLanguage.Rust, "1.82.0",
                DocumentationAuthority.NormativeReference),
        };
        var current = Embed("Rust ownership in the current edition", [1f, 0f], new string('b', 32)) with
        {
            Metadata = new KnowledgeRankingMetadata(DocumentationLanguage.Rust, "1.83.0",
                DocumentationAuthority.NormativeReference),
        };
        var thirdParty = current with
        {
            Chunk = current.Chunk with { SourceId = new string('c', 32) },
            Metadata = new KnowledgeRankingMetadata(DocumentationLanguage.Rust, "1.83.0",
                DocumentationAuthority.ApprovedThirdParty),
        };

        var exact = KnowledgeRanking.RankHybrid(Project, Digest, [1f, 0f], "ownership",
            [old, current], language: DocumentationLanguage.Rust, version: "1.83.0");
        Assert.Equal(current.Chunk, Assert.Single(exact).Chunk);

        var normative = KnowledgeRanking.RankHybrid(Project, Digest, [1f, 0f], "ownership",
            [current, thirdParty], authority: DocumentationAuthority.NormativeReference);
        Assert.Equal(current.Chunk, Assert.Single(normative).Chunk);
    }

    [Fact]
    public void Hybrid_ranking_filters_framework_specific_documentation_by_exact_target()
    {
        var ecma = Embed("JavaScript language behavior", [1f, 0f], new string('a', 32)) with
        {
            Metadata = new KnowledgeRankingMetadata(DocumentationLanguage.JavaScript, "ES2024",
                DocumentationAuthority.NormativeReference),
        };
        var react = Embed("React useEffect guidance", [1f, 0f], new string('b', 32)) with
        {
            Metadata = new KnowledgeRankingMetadata(DocumentationLanguage.JavaScript, "ES2024",
                DocumentationAuthority.OfficialEcosystem, DocumentationFramework.React, "19.3.1"),
        };

        var plain = KnowledgeRanking.RankHybrid(Project, Digest, [1f, 0f], "guidance", [ecma, react],
            framework: null, frameworkVersion: null);
        Assert.Equal(ecma.Chunk, Assert.Single(plain).Chunk);

        var exact = KnowledgeRanking.RankHybrid(Project, Digest, [1f, 0f], "guidance", [ecma, react],
            language: DocumentationLanguage.JavaScript, version: "ES2024",
            framework: DocumentationFramework.React, frameworkVersion: "19.3.1");
        Assert.Equal(react.Chunk, Assert.Single(exact).Chunk);

        var wrongVersion = KnowledgeRanking.RankHybrid(Project, Digest, [1f, 0f], "guidance", [react],
            language: DocumentationLanguage.JavaScript, version: "ES2024",
            framework: DocumentationFramework.React, frameworkVersion: "19.2.0");
        Assert.Empty(wrongVersion);
    }

    [Fact]
    public void Hybrid_ranking_preserves_distinct_citation_chunks_and_stable_ties()
    {
        var first = Embed("The exact API signature is stable.", [1f, 0f], new string('a', 32));
        var second = Embed("The exact API signature is stable.", [1f, 0f], new string('b', 32));
        var ordered = KnowledgeRanking.RankHybrid(Project, Digest, [1f, 0f], "exact API signature",
            [second, first], limit: 2);
        var repeated = KnowledgeRanking.RankHybrid(Project, Digest, [1f, 0f], "exact API signature",
            [first, second], limit: 2);

        Assert.Equal(new[] { first.Chunk, second.Chunk }, ordered.Select(match => match.Chunk));
        Assert.Equal(ordered, repeated);
        Assert.Equal(new[] { first.Chunk.SourceId, second.Chunk.SourceId },
            ordered.Select(match => match.Chunk.SourceId).Distinct(StringComparer.Ordinal));
        Assert.All(ordered, match => Assert.Equal(Sha256Hex.Of(match.Chunk.Text).Value, match.Chunk.TextSha256));
    }
}
