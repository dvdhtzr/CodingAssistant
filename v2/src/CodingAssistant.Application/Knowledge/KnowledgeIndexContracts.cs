using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

public sealed record KnowledgeIndexRequest(ProjectId ProjectId, string SourceId, int Version,
    string ApprovalSha256, string RequestId, string? Confirmation);

public sealed record KnowledgeEmbeddingResult(IReadOnlyList<float> Vector, string LeaseId,
    string ModelDigest, string InputSha256, string VectorSha256);

public interface IKnowledgeEmbedding
{
    Task<KnowledgeEmbeddingResult> EmbedAsync(ProjectId projectId, string requestId, string input,
        string inputSha256, string model, string modelDigest,
        Func<CancellationToken, Task> requireCurrent, CancellationToken cancellation);
}

public interface IKnowledgeIndexStore
{
    Task<KnowledgeSourceVersion> BeginAsync(KnowledgeIndexRequest request, CancellationToken cancellation);

    Task<KnowledgeSourceVersion> RequireIndexingAsync(KnowledgeIndexRequest request, CancellationToken cancellation);

    Task PublishAsync(KnowledgeIndexRequest request, IReadOnlyList<KnowledgeIndexEntry> entries,
        CancellationToken cancellation);

    Task StopAsync(KnowledgeIndexRequest request, CancellationToken cancellation);

    Task RecoverAsync(CancellationToken cancellation);
}
