using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

/// <summary>Metadata-only owner list; source content is not returned implicitly.</summary>
public sealed record KnowledgeSourceSummary(string SourceId, int Version, string Title,
    string SourceSha256, string ApprovalSha256, string Model, string ModelDigest,
    DateTimeOffset ApprovedUtc, bool Authorized, string IndexState, string? IndexSha256, string? ProvenanceJson = null);

/// <summary>All source transitions must recheck exact current authority within the persistence transaction.</summary>
public interface IKnowledgeSourceStore
{
    Task<KnowledgeSourceSummary> ApproveAsync(KnowledgeSourceDraft draft, string? confirmation,
        CancellationToken cancellation);

    Task<IReadOnlyList<KnowledgeSourceSummary>> ListAsync(ProjectId projectId, CancellationToken cancellation);

    Task<KnowledgeSourceVersion> RequireCurrentAsync(ProjectId projectId, string sourceId, int version,
        string approvalSha256, CancellationToken cancellation);

    Task RevokeAsync(ProjectId projectId, string sourceId, int version, string approvalSha256,
        string? confirmation, CancellationToken cancellation);
}
