using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

public sealed record KnowledgeSourceSelection(string SourceId, int Version, string ApprovalSha256);

public sealed record KnowledgeSearchRequest(string Query, IReadOnlyList<KnowledgeSourceSelection> Sources,
    string? Confirmation, int Limit = 4);

public sealed record KnowledgeSearchPreview(string Confirmation, string QuerySha256, string Model, string ModelDigest);

public sealed record KnowledgeCitation(string SourceId, int Version, string Title, string SourceSha256,
    string ApprovalSha256, string IndexSha256, int Offset, string TextSha256, string Text, double Similarity);

public sealed record KnowledgeSearchResult(string QuerySha256, string Model, string ModelDigest, string QueryLeaseId,
    IReadOnlyList<KnowledgeCitation> Citations)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RoleQueryNonce { get; init; }
}

public interface IKnowledgeRetrievalStore
{
    Task<IReadOnlyList<KnowledgeSourceVersion>> ReadSelectedAsync(ProjectId projectId,
        IReadOnlyList<KnowledgeSourceSelection> selection, CancellationToken cancellation);

    Task<IReadOnlyList<ActivityEvent>> ReadUsageAsync(ProjectId projectId, string proposalSha256, CancellationToken cancellation);
}
