namespace CodingAssistant.Domain.Knowledge;

/// <summary>
/// Turns one staged passage into the draft the existing approval path takes. There is no second
/// approval path: the owner's exact phrase, the version fencing and the immutability all stay where
/// they are. What this adds is that the provenance comes from the snapshot, never from a caller, so
/// nothing can claim a passage came from a documentation host when it did not.
/// </summary>
public static class DocumentationApproval
{
    /// <summary>How long an owner's documentation review stands before it has to be made again.</summary>
    public const int ReviewDays = 180;

    /// <summary>
    /// The draft for a staged passage. <paramref name="purposes"/> is the owner's choice of which roles
    /// may see it; everything else is taken from the snapshot the owner was shown.
    /// </summary>
    public static KnowledgeSourceDraft Draft(StagedDocumentation staged, DocumentationProfile profile,
        IReadOnlyList<KnowledgePurpose> purposes, string model, string modelDigest, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(staged);
        ArgumentNullException.ThrowIfNull(profile);
        var snapshot = staged.Snapshot(profile, now);
        var provenance = new KnowledgeProvenance(
            KnowledgeOrigin.AuthoritativeDocumentation,
            KnowledgeClaim.Reference,
            snapshot.CanonicalUrl,
            Revision(snapshot),
            snapshot.License,
            DateOnly.FromDateTime(now.UtcDateTime),
            DateOnly.FromDateTime(now.UtcDateTime.AddDays(ReviewDays)),
            Limitations(snapshot),
            purposes,
            // The host read that produced this passage, by the sequence and digest the staging row was
            // built from. The curation record requires exactly one such pointer for this origin, so a
            // passage cannot be approved as documentation unless the read that produced it is recorded.
            [new KnowledgeEvidencePointer(staged.ReadEventSequence, staged.ReadEventSha256)]);

        // Serializing it here means an invalid provenance is refused before anything is stored.
        _ = KnowledgeCuration.Serialize(provenance);
        return new KnowledgeSourceDraft(staged.ProjectId, SourceId(staged), 0, null, staged.Title, staged.Text,
            model, modelDigest, provenance);
    }

    /// <summary>
    /// The source this passage is: its own content, under the profile it came from. The same passage
    /// fetched again is the same source, so approving it twice cannot make two.
    /// </summary>
    public static string SourceId(StagedDocumentation staged)
    {
        ArgumentNullException.ThrowIfNull(staged);
        return staged.ContentSha256[..32];
    }

    /// <summary>What was read, and exactly which text of it: the document's own version and the passage.</summary>
    private static string Revision(DocumentationSnapshot snapshot) =>
        snapshot.DocumentVersion + " @ " + snapshot.ContentSha256[..16] +
        " (" + snapshot.ProfileId + " v" + snapshot.ProfileVersion + ")";

    /// <summary>
    /// What the passage cannot be relied on for. It names the version the document states, because a
    /// project targeting another version is the mismatch most likely to mislead a role.
    /// </summary>
    private static string Limitations(DocumentationSnapshot snapshot) =>
        "Documentation for " + snapshot.Language + " " + snapshot.DocumentVersion + ", read from " +
        snapshot.CanonicalUrl + " on " + snapshot.RetrievedUtc.ToString("yyyy-MM-dd") +
        ". It describes that version only, it is reference material and not a decision, and it was not " +
        "verified against this project.";
}
