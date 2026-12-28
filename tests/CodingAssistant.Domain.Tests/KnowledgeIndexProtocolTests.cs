using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class KnowledgeIndexProtocolTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_published_index_round_trips_only_the_exact_chunk_and_embedding_receipts()
    {
        var source = Source("The approved TypeScript handbook passage.");
        var requestId = HexId.New();
        source.BeginIndex(requestId, KnowledgeIndexProtocol.Confirmation(source, requestId), Now);
        var chunk = KnowledgeChunker.Split(source.ProjectId, source.SourceId, source.Text).Single();
        var vector = new[] { 1f, .25f };
        var entry = Entry(source, chunk, vector, HexId.New());

        var validated = KnowledgeIndexProtocol.Validate(source, [entry]);
        Assert.Equal(validated.Sha256, Sha256Hex.Of(validated.Json).Value);
        var read = KnowledgeIndexProtocol.Read(source, validated.Json, validated.Sha256);

        var roundTripped = Assert.Single(read);
        Assert.Equal(entry.Offset, roundTripped.Offset);
        Assert.Equal(entry.TextSha256, roundTripped.TextSha256);
        Assert.Equal(entry.RequestId, roundTripped.RequestId);
        Assert.Equal(entry.LeaseId, roundTripped.LeaseId);
        Assert.Equal(entry.VectorSha256, roundTripped.VectorSha256);
        Assert.Equal(entry.Vector, roundTripped.Vector);
        Assert.Throws<DomainException>(() => KnowledgeIndexProtocol.Read(source,
            validated.Json, Sha256Hex.Of("different index").Value));
    }

    [Fact]
    public void Index_validation_refuses_changed_chunk_request_vector_lease_or_source_binding()
    {
        var source = Source("The approved React guidance passage.");
        var requestId = HexId.New();
        source.BeginIndex(requestId, KnowledgeIndexProtocol.Confirmation(source, requestId), Now);
        var chunk = KnowledgeChunker.Split(source.ProjectId, source.SourceId, source.Text).Single();
        var entry = Entry(source, chunk, [1f, 0f], HexId.New());

        Assert.Throws<DomainException>(() => KnowledgeIndexProtocol.Validate(source,
            [entry with { Offset = 1 }]));
        Assert.Throws<DomainException>(() => KnowledgeIndexProtocol.Validate(source,
            [entry with { RequestId = HexId.New() }]));
        Assert.Throws<DomainException>(() => KnowledgeIndexProtocol.Validate(source,
            [entry with { Vector = [0f, 1f] }]));
        Assert.Throws<DomainException>(() => KnowledgeIndexProtocol.Validate(source,
            [entry with { LeaseId = "not-a-lease" }]));
        var malformed = "[{\"Offset\":0,\"TextSha256\":\"bad\",\"RequestId\":null,\"LeaseId\":null,\"VectorSha256\":\"bad\",\"Vector\":null}]";
        Assert.Throws<DomainException>(() => KnowledgeIndexProtocol.Read(source, malformed,
            Sha256Hex.Of(malformed).Value));
    }

    [Fact]
    public void Index_confirmation_binds_the_approved_source_and_model_identity()
    {
        var source = Source("React official guidance");
        var requestId = HexId.New();
        var confirmation = KnowledgeIndexProtocol.Confirmation(source, requestId);

        Assert.StartsWith("INDEX KNOWLEDGE ", confirmation, StringComparison.Ordinal);
        Assert.NotEqual(confirmation, KnowledgeIndexProtocol.Confirmation(source, HexId.New()));
        Assert.NotEqual(confirmation, KnowledgeIndexProtocol.Confirmation(
            Source(source.Text, Sha256Hex.Of("different model").Value), requestId));
    }

    [Fact]
    public void Failed_publication_is_atomic_and_recovery_fences_the_partial_index()
    {
        var source = Source("The approved JavaScript reference passage.");
        var requestId = HexId.New();
        source.BeginIndex(requestId, KnowledgeIndexProtocol.Confirmation(source, requestId), Now);
        var chunk = KnowledgeChunker.Split(source.ProjectId, source.SourceId, source.Text).Single();
        var entry = Entry(source, chunk, [1f, 0f], HexId.New());

        Assert.Throws<DomainException>(() => source.PublishIndex(requestId,
            [entry with { Offset = 1 }], Now));
        Assert.Equal(KnowledgeIndexState.Indexing, source.IndexState);
        Assert.Null(source.IndexJson);
        Assert.Null(source.IndexSha256);

        source.StopIndex(requestId, interrupted: true, Now);
        Assert.Equal(KnowledgeIndexState.Interrupted, source.IndexState);
        Assert.Null(source.IndexJson);
        Assert.Throws<DomainException>(() => source.ReadIndex());
    }

    [Fact]
    public void Index_validation_refuses_duplicate_receipts_and_inconsistent_dimensions()
    {
        var source = Source(new string('x', KnowledgeChunker.MaximumChunkCharacters + 1));
        var requestId = HexId.New();
        source.BeginIndex(requestId, KnowledgeIndexProtocol.Confirmation(source, requestId), Now);
        var chunks = KnowledgeChunker.Split(source.ProjectId, source.SourceId, source.Text);
        Assert.True(chunks.Count > 1);
        var entries = chunks.Select(chunk => Entry(source, chunk, [1f, 0f], HexId.New())).ToArray();

        Assert.Throws<DomainException>(() => KnowledgeIndexProtocol.Validate(source,
            [entries[0] with { LeaseId = entries[1].LeaseId }, entries[1]]));
        var threeDimensions = new[] { 1f, 0f, .5f };
        Assert.Throws<DomainException>(() => KnowledgeIndexProtocol.Validate(source,
            [entries[0], entries[1] with
            {
                Vector = threeDimensions,
                VectorSha256 = KnowledgeIndexProtocol.VectorHash(threeDimensions),
            }]));
    }

    private static KnowledgeIndexEntry Entry(KnowledgeSourceVersion source, KnowledgeChunk chunk,
        IReadOnlyList<float> vector, string leaseId) => new(
        chunk.Offset, chunk.TextSha256, KnowledgeIndexProtocol.ChunkRequestId(source, chunk), leaseId,
        KnowledgeIndexProtocol.VectorHash(vector), vector);

    private static KnowledgeSourceVersion Source(string text, string? modelDigest = null)
    {
        var projectId = ProjectId.New();
        var sourceId = HexId.New();
        var draft = new KnowledgeSourceDraft(projectId, sourceId, 0, null, "Approved reference", text,
            "nomic-embed-text:v1.5", modelDigest ?? Sha256Hex.Of("embedding model").Value);
        return KnowledgeSourceVersion.Approve(draft, KnowledgeSourceApproval.Preview(draft).Confirmation, Now);
    }
}
