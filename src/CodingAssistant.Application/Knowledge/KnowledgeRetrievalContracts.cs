using CodingAssistant.Domain;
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
    string CanonicalUrl, string SnapshotSha256, DocumentationFramework? Framework = null,
    string? FrameworkVersion = null, string? ProfileId = null, string? ProfileSha256 = null,
    string? RegistrySha256 = null);

public enum KnowledgeCitationKind
{
    ProjectReference,
    InstitutionalLearning,
    OfficialDocumentation,
}

public sealed record KnowledgeCitation(string SourceId, int Version, string Title, string SourceSha256,
    string ApprovalSha256, string IndexSha256, int Offset, string TextSha256, string Text, double Similarity)
{
    /// <summary>Host-derived classification; it is never supplied by a model or caller.</summary>
    public KnowledgeCitationKind Kind { get; init; } = KnowledgeCitationKind.ProjectReference;

    /// <summary>Set only for a source approved as authoritative documentation; null for every other.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DocumentationCitation? Documentation { get; init; }
}

public sealed record KnowledgeSearchResult(string QuerySha256, string Model, string ModelDigest, string QueryLeaseId,
    IReadOnlyList<KnowledgeCitation> Citations)
{
    public KnowledgeRetrievalDiagnostics? Diagnostics { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RoleQueryNonce { get; init; }
}

/// <summary>Bounded host-derived retrieval metadata; never contains query text or model output.</summary>
public sealed record KnowledgeRetrievalDiagnostics(string RankingProtocol, DocumentationLanguage? Language,
    string? LanguageVersion, int SourceCount, int CandidateCount, int ResultCount, int ContextCharacters,
    bool DocumentationFilterApplied, DocumentationFramework? Framework = null, string? FrameworkVersion = null)
{
    public KnowledgeRetrievalDiagnostics Require()
    {
        if (string.IsNullOrWhiteSpace(RankingProtocol) || RankingProtocol.Length > 80 ||
            SourceCount is < 0 or > KnowledgeRetrievalService.MaximumSources ||
            CandidateCount is < 0 or > KnowledgeRanking.MaximumCandidates ||
            ResultCount is < 0 or > KnowledgeRanking.MaximumResults ||
            ContextCharacters is < 0 or > KnowledgeRanking.MaximumContextCharacters ||
            (Language is null) != (LanguageVersion is null) ||
            (Language is { } language && !DocumentationVersion.IsValid(language, LanguageVersion!)) ||
            (Framework is null) != (FrameworkVersion is null))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (Framework is { } framework)
        {
            new ProjectFrameworkTarget(framework, FrameworkVersion!).Require();
        }

        return this;
    }
}

public interface IKnowledgeRetrievalStore
{
    Task<IReadOnlyList<KnowledgeSourceVersion>> ReadSelectedAsync(ProjectId projectId,
        IReadOnlyList<KnowledgeSourceSelection> selection, CancellationToken cancellation);

    Task<IReadOnlyList<ActivityEvent>> ReadUsageAsync(ProjectId projectId, string proposalSha256, CancellationToken cancellation);
}
