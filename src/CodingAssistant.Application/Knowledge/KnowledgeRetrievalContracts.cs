using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

public sealed record KnowledgeSourceSelection(string SourceId, int Version, string ApprovalSha256);

public sealed record KnowledgeSearchRequest(string Query, IReadOnlyList<KnowledgeSourceSelection> Sources,
    string? Confirmation, int Limit = 4);

public sealed record KnowledgeSearchPreview(string Confirmation, string QuerySha256, string Model, string ModelDigest);

/// <summary>
/// What a citation is, when it is official documentation: the authority it carries, the language
/// version it describes and the address it was read from. A packet keeps this beside the text so that
/// an official fact is never mistaken for a project rule, and so that a disagreement between two
/// citations can be reported with their authority rather than silently resolved.
/// </summary>
public sealed record DocumentationCitation(string Authority, string Language, string DocumentVersion,
    string CanonicalUrl);

public sealed record KnowledgeCitation(string SourceId, int Version, string Title, string SourceSha256,
    string ApprovalSha256, string IndexSha256, int Offset, string TextSha256, string Text, double Similarity)
{
    /// <summary>Set only for a source approved as authoritative documentation; null for every other.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DocumentationCitation? Documentation { get; init; }
}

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
