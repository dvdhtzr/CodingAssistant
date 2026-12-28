using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class DocumentationStagingTests
{
    private static readonly DateTimeOffset Retrieved = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 11, 0, 0, TimeSpan.Zero);
    private const string Url = "https://docs.python.org/3.13/library/csv.html";

    private static DocumentationProfile Profile => DocumentationProfileTests.Profile();

    private static StagedDocumentation Staged(DocumentationProfile profile)
    {
        var excerpt = DocumentationPage.Excerpts(DocumentationFixtures.Page(DocumentationFixtures.CsvLibrary))[0];
        var snapshot = DocumentationPage.Snapshots(profile, "3.13", Url, "3.13", [excerpt], Retrieved,
            DocumentationCacheStatus.Fetched, Now)[0];
        return StagedDocumentation.Stage(HexId.New(), ProjectId.New(), profile, snapshot, excerpt, 7,
            Sha256Hex.Of("read event").Value, Now);
    }

    [Fact]
    public void A_staged_passage_keeps_the_snapshot_the_owner_was_shown()
    {
        var profile = Profile;
        var staged = Staged(profile);

        Assert.Equal(Url, staged.CanonicalUrl);
        Assert.Equal(Retrieved, staged.RetrievedUtc);
        Assert.Equal(7, staged.ReadEventSequence);
        Assert.Equal(Sha256Hex.Of(staged.Text).Value, staged.ContentSha256);

        var snapshot = staged.Snapshot(profile, Now);
        Assert.Equal(staged.ContentSha256, snapshot.ContentSha256);
        Assert.Equal("3.13", snapshot.DocumentVersion);
        Assert.Equal(profile.Digest(), snapshot.ProfileSha256);
    }

    [Fact]
    public void The_draft_it_makes_carries_the_provenance_of_what_was_read()
    {
        var profile = Profile;
        var staged = Staged(profile);

        var draft = DocumentationApproval.Draft(staged, profile, [KnowledgePurpose.Implementation], "nomic-embed-text:v1.5",
            Sha256Hex.Of("model").Value, Now);

        var provenance = Assert.IsType<KnowledgeProvenance>(draft.Provenance);
        Assert.Equal(KnowledgeOrigin.AuthoritativeDocumentation, provenance.Origin);
        Assert.Equal(KnowledgeClaim.Reference, provenance.Claim);
        Assert.Equal(Url, provenance.Locator);
        Assert.Equal(profile.License, provenance.License);
        Assert.Contains("3.13", provenance.Revision, StringComparison.Ordinal);
        Assert.Contains(Url, provenance.Limitations, StringComparison.Ordinal);
        Assert.Equal(staged.Snapshot(profile, Now).Digest(profile, Now), provenance.SnapshotSha256);
        // The draft names the host read that produced the passage, and names only that: the curation
        // record requires exactly one pointer for this origin, and it is the staged row's own read.
        var pointer = Assert.Single(provenance.Evidence);
        Assert.Equal(staged.ReadEventSequence, pointer.Sequence);
        Assert.Equal(staged.ReadEventSha256, pointer.EventSha256);
        Assert.Equal(7, staged.ReadEventSequence);

        // And the existing approval path accepts it as it stands.
        var preview = KnowledgeSourceApproval.Preview(draft);
        Assert.StartsWith("APPROVE KNOWLEDGE ", preview.Confirmation, StringComparison.Ordinal);
        Assert.Equal(staged.Text, KnowledgeSourceVersion.Approve(draft, preview.Confirmation, Now).Text);
    }
    [Fact]
    public void The_origin_a_version_records_is_the_one_its_provenance_states()
    {
        var profile = Profile;
        var staged = Staged(profile);
        var draft = DocumentationApproval.Draft(staged, profile, [KnowledgePurpose.Implementation],
            "nomic-embed-text:v1.5", Sha256Hex.Of("model").Value, Now);

        // The column the documentation allowance is counted by is filled from the provenance, never by
        // a caller, so a passage cannot be stored as documentation while its curation record says other.
        var approved = KnowledgeSourceVersion.Approve(draft, KnowledgeSourceApproval.Preview(draft).Confirmation, Now);
        Assert.Equal(KnowledgeOrigin.AuthoritativeDocumentation, approved.Origin);
        Assert.Equal(approved.Origin, KnowledgeCuration.Read(approved.ProvenanceJson!).Origin);

        // A source the owner wrote has no provenance at all, and so counts against their own allowance.
        var written = new KnowledgeSourceDraft(staged.ProjectId, HexId.New(), 0, null, "Storage policy",
            "Use SQLite WAL.", "nomic-embed-text:v1.5", Sha256Hex.Of("model").Value);
        Assert.Null(KnowledgeSourceVersion
            .Approve(written, KnowledgeSourceApproval.Preview(written).Confirmation, Now).Origin);
    }
}
