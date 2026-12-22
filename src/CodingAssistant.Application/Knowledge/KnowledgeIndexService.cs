using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.Knowledge;

/// <summary>Owner-confirmed single-version indexing. No automatic replay or partially published index.</summary>
public sealed partial class KnowledgeIndexService(IKnowledgeIndexStore store, IKnowledgeEmbedding embeddings,
    IModelCatalog catalog, ILogger<KnowledgeIndexService> logger)
{
    public async Task IndexAsync(KnowledgeIndexRequest request, CancellationToken cancellation)
    {
        var source = await store.BeginAsync(request, cancellation);
        try
        {
            if (await catalog.DigestAsync(source.Model, cancellation) != source.ModelDigest)
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            var entries = new List<KnowledgeIndexEntry>();
            foreach (var chunk in KnowledgeChunker.Split(source.ProjectId, source.SourceId, source.Text))
            {
                cancellation.ThrowIfCancellationRequested();
                var requestId = KnowledgeIndexProtocol.ChunkRequestId(source, chunk);
                var result = await embeddings.EmbedAsync(source.ProjectId, requestId, chunk.Text, chunk.TextSha256,
                    source.Model, source.ModelDigest, RequireCurrentAsync, cancellation);
                if (result.InputSha256 != chunk.TextSha256 || result.ModelDigest != source.ModelDigest ||
                    result.VectorSha256 != KnowledgeIndexProtocol.VectorHash(result.Vector))
                {
                    throw new DomainException(ErrorCode.ModelOutputRejected);
                }

                entries.Add(new(chunk.Offset, chunk.TextSha256, requestId, result.LeaseId, result.VectorSha256, result.Vector));
            }

            cancellation.ThrowIfCancellationRequested();
            await store.PublishAsync(request, entries, cancellation);
        }
        catch
        {
            try
            {
                await store.StopAsync(request, CancellationToken.None);
            }
            catch (Exception exception)
            {
                LogStopFailed(exception, request.RequestId);
            }

            throw;
        }

        async Task RequireCurrentAsync(CancellationToken token)
        {
            _ = await store.RequireIndexingAsync(request, token);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Knowledge index {RequestId} could not be stopped")]
    private partial void LogStopFailed(Exception exception, string requestId);
}
