using System.Text;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

/// <summary>Explicitly selected current, published project knowledge. No implicit corpus or provider fallback.</summary>
public sealed class KnowledgeRetrievalService(IKnowledgeRetrievalStore store, IKnowledgeEmbedding embeddings,
    IModelCatalog catalog)
{
    public const int MaximumQueryCharacters = 2_000;
    public const int MaximumSources = 16;

    public async Task<KnowledgeSearchPreview> PreviewAsync(ProjectId projectId, KnowledgeSearchRequest request,
        CancellationToken cancellation)
    {
        var sources = await ReadAsync(projectId, request, cancellation);
        return Preview(projectId, request, sources);
    }

    public async Task<KnowledgeSearchResult> SearchAsync(ProjectId projectId, KnowledgeSearchRequest request,
        CancellationToken cancellation)
    {
        var sources = await ReadAsync(projectId, request, cancellation);
        var preview = Preview(projectId, request, sources);
        if (request.Confirmation != preview.Confirmation)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        if (await catalog.DigestAsync(preview.Model, cancellation) != preview.ModelDigest)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        var result = await embeddings.EmbedAsync(projectId, HexId.New(), request.Query, preview.QuerySha256,
            preview.Model, preview.ModelDigest, RequireCurrentAsync, cancellation);
        if (result.InputSha256 != preview.QuerySha256 || result.ModelDigest != preview.ModelDigest ||
            !HexId.IsValid(result.LeaseId) || result.VectorSha256 != KnowledgeIndexProtocol.VectorHash(result.Vector))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        // Re-read the exact approved indexes after inference, rather than ranking stale snapshots.
        var current = await ReadAsync(projectId, request, cancellation);
        RequireSame(current);
        var candidates = current.SelectMany(source =>
        {
            var chunks = KnowledgeChunker.Split(projectId, source.SourceId, source.Text);
            return chunks.Zip(source.ReadIndex(), (chunk, entry) =>
                new EmbeddedKnowledgeChunk(chunk, source.ModelDigest, entry.Vector));
        }).ToArray();
        var byId = current.ToDictionary(s => s.SourceId, StringComparer.Ordinal);
        var matches = KnowledgeRanking.Rank(projectId, preview.ModelDigest, result.Vector, candidates, request.Limit);
        var citations = matches.Select(match =>
        {
            var source = byId[match.Chunk.SourceId];
            return new KnowledgeCitation(source.SourceId, source.Version, source.Title, source.SourceSha256,
                source.ApprovalSha256, source.IndexSha256!, match.Chunk.Offset, match.Chunk.TextSha256,
                match.Chunk.Text, match.Similarity);
        }).ToArray();
        cancellation.ThrowIfCancellationRequested();
        return new(preview.QuerySha256, preview.Model, preview.ModelDigest, result.LeaseId, citations);

        void RequireSame(IReadOnlyList<KnowledgeSourceVersion> selected)
        {
            if (Preview(projectId, request, selected) != preview)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }

        async Task RequireCurrentAsync(CancellationToken token)
        {
            RequireSame(await ReadAsync(projectId, request, token));
        }
    }

    private async Task<IReadOnlyList<KnowledgeSourceVersion>> ReadAsync(ProjectId projectId,
        KnowledgeSearchRequest request, CancellationToken cancellation)
    {
        _ = ProjectId.Parse(projectId.Value);
        if (string.IsNullOrWhiteSpace(request.Query) || request.Query.Length > MaximumQueryCharacters ||
            request.Sources is null || request.Sources.Count is < 1 or > MaximumSources ||
            request.Limit is < 1 or > KnowledgeRanking.MaximumResults ||
            request.Sources.Any(s => s is null || !HexId.IsValid(s.SourceId) || s.Version < 1 ||
                !Sha256Hex.IsValid(s.ApprovalSha256)) ||
            request.Sources.Select(s => s.SourceId).Distinct(StringComparer.Ordinal).Count() != request.Sources.Count)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        try
        {
            _ = new UTF8Encoding(false, true).GetByteCount(request.Query);
        }
        catch (EncoderFallbackException)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return await store.ReadSelectedAsync(projectId, request.Sources, cancellation);
    }

    private static KnowledgeSearchPreview Preview(ProjectId projectId, KnowledgeSearchRequest request,
        IReadOnlyList<KnowledgeSourceVersion> sources)
    {
        if (sources.Count != request.Sources.Count || sources.Count == 0)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var model = sources[0].Model;
        var digest = sources[0].ModelDigest;
        if (sources.Any(s => s.ProjectId != projectId || !s.IsAuthorized || s.IndexState != KnowledgeIndexState.Published ||
            s.IndexSha256 is null || s.Model != model || s.ModelDigest != digest ||
            !request.Sources.Any(selected => selected.SourceId == s.SourceId && selected.Version == s.Version &&
                selected.ApprovalSha256 == s.ApprovalSha256)))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var querySha256 = Sha256Hex.Of(request.Query).Value;
        var binding = CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-search-v1",
            projectId = projectId.Value,
            querySha256,
            request.Limit,
            model,
            digest,
            sources = sources.OrderBy(s => s.SourceId, StringComparer.Ordinal)
                .Select(s => new { s.SourceId, s.Version, s.ApprovalSha256, s.IndexSha256 }),
        }).Value;
        return new("SEARCH KNOWLEDGE " + binding, querySha256, model, digest);
    }
}
