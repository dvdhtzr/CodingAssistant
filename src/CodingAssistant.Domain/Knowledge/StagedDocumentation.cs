using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;

namespace CodingAssistant.Domain.Knowledge;

/// <summary>
/// One passage of one fetched page, held until the owner approves or discards it. Staging is not
/// knowledge: nothing here is indexed, retrieved or shown to an agent, and an approved passage does not
/// depend on its row surviving. The row exists so that what the owner reads is exactly what was
/// fetched, and so that the same unchanged page cannot be staged twice.
/// </summary>
public sealed class StagedDocumentation
{
    // For EF Core materialization only.
    private StagedDocumentation()
    {
        Id = ProfileId = SnapshotJson = Title = Text = ContentSha256 = CanonicalUrl = ReadEventSha256 = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public string ProfileId { get; private set; }

    /// <summary>The snapshot as canonical JSON, exactly as it will be recorded against the approval.</summary>
    public string SnapshotJson { get; private set; }

    public string CanonicalUrl { get; private set; }

    /// <summary>The passage's own heading, as a source title.</summary>
    public string Title { get; private set; }

    /// <summary>The passage itself. This is what the owner reads before approving it.</summary>
    public string Text { get; private set; }

    public string ContentSha256 { get; private set; }

    /// <summary>Where this passage sat in its page, so the owner can read them in order.</summary>
    public int Ordinal { get; private set; }

    /// <summary>The activity event of the read that produced it, which the approval cites as evidence.</summary>
    public long ReadEventSequence { get; private set; }

    public string ReadEventSha256 { get; private set; }

    public DateTimeOffset RetrievedUtc { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    /// <summary>
    /// Holds one passage, having checked that the snapshot describes this passage of this profile. The
    /// snapshot is serialized here rather than rebuilt later, so that approval cannot quietly use
    /// different metadata from the one the owner was shown.
    /// </summary>
    public static StagedDocumentation Stage(string id, ProjectId projectId, DocumentationProfile profile,
        DocumentationSnapshot snapshot, DocumentationExcerpt excerpt, long readEventSequence,
        string readEventSha256, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(excerpt);
        if (!HexId.IsValid(id) || readEventSequence <= 0 || !Sha256Hex.IsValid(readEventSha256) ||
            snapshot.ContentSha256 != excerpt.TextSha256 || Sha256Hex.Of(excerpt.Text).Value != excerpt.TextSha256 ||
            snapshot.ProfileId != profile.ProfileId || excerpt.Ordinal < 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new StagedDocumentation
        {
            Id = id,
            ProjectId = projectId,
            ProfileId = profile.ProfileId,
            SnapshotJson = DocumentationSnapshot.Serialize(snapshot, profile, now),
            CanonicalUrl = snapshot.CanonicalUrl,
            Title = excerpt.Title,
            Text = excerpt.Text,
            ContentSha256 = excerpt.TextSha256,
            Ordinal = excerpt.Ordinal,
            ReadEventSequence = readEventSequence,
            ReadEventSha256 = readEventSha256,
            RetrievedUtc = snapshot.RetrievedUtc,
            CreatedUtc = now,
        };
    }

    /// <summary>The snapshot this row holds, read back and checked against the profile it names.</summary>
    public DocumentationSnapshot Snapshot(DocumentationProfile profile, DateTimeOffset now) =>
        DocumentationSnapshot.Read(SnapshotJson, profile, now);

    /// <summary>The passage, as the excerpt it was.</summary>
    public DocumentationExcerpt Excerpt(DocumentationProfile profile, DateTimeOffset now) =>
        new(Snapshot(profile, now).HeadingPath, Title, Text, Ordinal, ContentSha256);
}
