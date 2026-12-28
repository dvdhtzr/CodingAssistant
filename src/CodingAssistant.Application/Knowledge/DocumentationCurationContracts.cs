using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

/// <summary>
/// One staged passage as the owner sees it, with the text they are being asked to approve. The
/// authority is its name rather than its number, so a page shows what it means and not an ordinal.
/// </summary>
public sealed record StagedDocumentationView(string Id, string ProfileId, string CanonicalUrl, string DocumentVersion,
    string Authority, IReadOnlyList<string> HeadingPath, string Title, string Text, int Ordinal,
    int Bytes, string ContentSha256, DateTimeOffset RetrievedUtc);

/// <summary>
/// What the owner is holding, and what room is left: how many passages may still be staged, and how
/// much of the documentation source allowance the project has used.
/// </summary>
public sealed record StagedDocumentationList(IReadOnlyList<StagedDocumentationView> Staged, int Held,
    int MaximumStaged, KnowledgeSourceAllowance Allowance);

/// <summary>What one read did. No page text is in it: the passages are read back from staging.</summary>
public sealed record DocumentationReadResult(string ProfileId, string LanguageVersion, int PagesRead,
    int PassagesStaged, int AlreadyStaged, long ReadEventSequence);

/// <summary>
/// Holds fetched passages until the owner approves or discards them. The read event and the passages it
/// produced are written together: staged documentation never exists without the evidence of its read.
/// </summary>
public interface IDocumentationStagingStore
{
    /// <summary>
    /// Appends the read event, then stages the passages the builder makes from its sequence and digest.
    /// A passage whose content is already staged is not staged again. Returns what was added.
    /// </summary>
    Task<IReadOnlyList<StagedDocumentation>> StageAsync(ProjectId projectId, ActivityEvent read,
        Func<long, string, IReadOnlyList<StagedDocumentation>> passages, CancellationToken cancellation);

    Task<IReadOnlyList<StagedDocumentation>> ListAsync(ProjectId projectId, CancellationToken cancellation);

    Task<StagedDocumentation?> FindAsync(ProjectId projectId, string id, CancellationToken cancellation);

    /// <summary>Removes one staged passage and records that the owner discarded it. False when it is gone.</summary>
    Task<bool> DiscardAsync(ProjectId projectId, string id, ActivityEvent discarded, CancellationToken cancellation);
}

/// <summary>One selected documentation source as the owner and the packet see it.</summary>
public sealed record DocumentationSelectionEntry(string SourceId, int Version, string ApprovalSha256, string Title,
    string CanonicalUrl, string DocumentVersion, string Authority, string Stability, bool ExactVersion,
    string ProfileId, int ProfileVersion, string ProfileSha256, string SnapshotSha256);

/// <summary>
/// What one selection decided. <c>Empty</c> says the assignment proceeds with no documentation behind
/// it; <c>NearestOnly</c> says everything chosen describes an older version than the one targeted.
/// </summary>
public sealed record DocumentationSelectionView(string Language, string Version, string Purpose,
    IReadOnlyList<DocumentationSelectionEntry> Chosen, IReadOnlyList<DocumentationSkip> Skipped,
    bool Empty, bool NearestOnly, long RecordedEventSequence, string? Framework = null,
    string? FrameworkVersion = null);
