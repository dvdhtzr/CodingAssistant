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
}
