using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

/// <summary>Metadata-only owner list; source content is not returned implicitly.</summary>
public sealed record KnowledgeSourceSummary(string SourceId, int Version, string Title,
    string SourceSha256, string ApprovalSha256, string Model, string ModelDigest,
    DateTimeOffset ApprovedUtc, bool Authorized, string IndexState, string? IndexSha256, string? ProvenanceJson = null);

/// <summary>
/// What one origin's allowance stands at. Documentation is counted apart from sources the owner wrote,
/// so a page split into many passages cannot consume the allowance meant for hand-written sources.
/// </summary>
public sealed record KnowledgeSourceAllowance(string Origin, int Authorized, int MaximumAuthorized,
    int Versions, int MaximumVersions);

/// <summary>All source transitions must recheck exact current authority within the persistence transaction.</summary>
public interface IKnowledgeSourceStore
{
    Task<KnowledgeSourceSummary> ApproveAsync(KnowledgeSourceDraft draft, string? confirmation,
        CancellationToken cancellation);

    Task<IReadOnlyList<KnowledgeSourceSummary>> ListAsync(ProjectId projectId, CancellationToken cancellation);

    /// <summary>How much of one origin's allowance the project has used, and how much it has.</summary>
    Task<KnowledgeSourceAllowance> AllowanceAsync(ProjectId projectId, KnowledgeOrigin origin,
        CancellationToken cancellation);

    Task<KnowledgeSourceVersion> RequireCurrentAsync(ProjectId projectId, string sourceId, int version,
        string approvalSha256, CancellationToken cancellation);

    Task RevokeAsync(ProjectId projectId, string sourceId, int version, string approvalSha256,
        string? confirmation, CancellationToken cancellation);
}
