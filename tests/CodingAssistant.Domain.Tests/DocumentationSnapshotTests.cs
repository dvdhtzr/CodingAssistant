using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class DocumentationSnapshotTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Retrieved = new(2026, 12, 23, 11, 0, 0, TimeSpan.Zero);
    private const string Url = "https://docs.python.org/3.13/library/csv.html";

    private static DocumentationProfile Profile() => DocumentationProfileTests.Profile();

    private static DocumentationSnapshot Snapshot() => new(
        DocumentationLanguage.Python, "3.13.1", "python-library-reference", 1, Profile().Digest(),
        Url, Url, Retrieved, Sha256Hex.Of("csv module reference").Value, "3.13",
        ["csv — CSV File Reading and Writing", "Reader Objects"],
        DocumentationAuthority.NormativeReference, DocumentationStability.Stable,
        "Python Software Foundation License v2", DocumentationCacheStatus.Fetched,
        "html-text.1", "heading-chunker.1");

    private static IReadOnlyList<DocumentationSnapshot> Invalid() =>
    [
        Snapshot() with { Language = DocumentationLanguage.Rust },
        Snapshot() with { LanguageVersion = "3.8" },
        Snapshot() with { LanguageVersion = "latest" },
        Snapshot() with { ProfileId = "python-tutorial" },
        Snapshot() with { ProfileVersion = 2 },
        Snapshot() with { ProfileSha256 = Sha256Hex.Of("another profile").Value },
        Snapshot() with { ProfileSha256 = "not-a-hash" },
        Snapshot() with { Authority = DocumentationAuthority.OfficialGuide },
        Snapshot() with { Authority = DocumentationAuthority.UntrustedWeb },
        Snapshot() with { Stability = DocumentationStability.Unstable },
        Snapshot() with { License = "Public domain" },
        Snapshot() with { ParserVersion = "html-text.2" },
        Snapshot() with { ChunkerVersion = "offset-chunker.1" },
        Snapshot() with { ContentSha256 = "short" },
        Snapshot() with { RequestedUrl = "https://evil.example.com/3.13/library/csv.html" },
        Snapshot() with { CanonicalUrl = "https://docs.python.org/3.13/library/json.html" },
        Snapshot() with { CanonicalUrl = "https://DOCS.PYTHON.ORG/3.13/library/csv.html" },
        Snapshot() with { RetrievedUtc = Now.AddMinutes(1) },
        Snapshot() with { RetrievedUtc = new DateTimeOffset(2019, 1, 1, 0, 0, 0, TimeSpan.Zero) },
        Snapshot() with { RetrievedUtc = new DateTimeOffset(2026, 12, 23, 11, 0, 0, TimeSpan.FromHours(1)) },
        Snapshot() with { RetrievedUtc = Retrieved.AddMilliseconds(250) },
        Snapshot() with { DocumentVersion = "" },
        Snapshot() with { DocumentVersion = " 3.13" },
        Snapshot() with { HeadingPath = [] },
        Snapshot() with { HeadingPath = [new string('h', 121)] },
        Snapshot() with { HeadingPath = ["lead\nline"] },
        Snapshot() with { HeadingPath = [.. Enumerable.Repeat("heading", 9)] },
    ];

    [Fact]
    public void A_snapshot_of_an_approved_profile_round_trips_exactly()
    {
        var snapshot = Snapshot();
        var json = DocumentationSnapshot.Serialize(snapshot, Profile(), Now);
        var read = DocumentationSnapshot.Read(json, Profile(), Now);
        // A record holding a list compares by reference, so the binding identity is what is checked.
        Assert.Equal(snapshot.Digest(Profile(), Now), read.Digest(Profile(), Now));
        Assert.Equal(snapshot.HeadingPath, read.HeadingPath);
        Assert.Equal(snapshot.RetrievedUtc, read.RetrievedUtc);
        Assert.Equal(snapshot.CanonicalUrl, read.CanonicalUrl);
        Assert.Equal(json, DocumentationSnapshot.Serialize(read, Profile(), Now));
        Assert.True(json.Length <= DocumentationSnapshot.MaximumMetadataBytes);
    }

    [Fact]
    public void A_snapshot_that_does_not_match_its_profile_is_refused()
    {
        Assert.All(Invalid(), snapshot =>
        {
            Assert.Throws<DomainException>(() => snapshot.Require(Profile(), Now));
            Assert.Throws<DomainException>(() => DocumentationSnapshot.Serialize(snapshot, Profile(), Now));
            Assert.Throws<DomainException>(() => snapshot.Digest(Profile(), Now));
        });
    }

    [Fact]
    public void Metadata_that_was_edited_after_it_was_written_is_refused()
    {
        var json = DocumentationSnapshot.Serialize(Snapshot(), Profile(), Now);

        // The same values, written in another order: canonical metadata has exactly one form.
        var reordered = "{\"language\":0," + json["{".Length..];
        Assert.Throws<DomainException>(() => DocumentationSnapshot.Read(reordered, Profile(), Now));

        // A property this record does not declare.
        var extra = json[..^1] + ",\"trusted\":true}";
        Assert.Equal(ErrorCode.InvalidInput,
            Assert.Throws<DomainException>(() => DocumentationSnapshot.Read(extra, Profile(), Now)).Error);

        Assert.Equal(ErrorCode.InvalidInput,
            Assert.Throws<DomainException>(() => DocumentationSnapshot.Read("not json", Profile(), Now)).Error);
    }

    [Fact]
    public void The_digest_binds_the_documentation_and_not_where_it_was_read_from()
    {
        var snapshot = Snapshot();
        var digest = snapshot.Digest(Profile(), Now);
        Assert.Equal(digest, Snapshot().Digest(Profile(), Now));

        // The same page, served from the cache, is the same documentation.
        Assert.Equal(digest, (snapshot with { CacheStatus = DocumentationCacheStatus.Cached })
            .Digest(Profile(), Now));

        // Different text, a different heading path or a different page is not.
        Assert.NotEqual(digest, (snapshot with { ContentSha256 = Sha256Hex.Of("edited").Value })
            .Digest(Profile(), Now));
        Assert.NotEqual(digest, (snapshot with { HeadingPath = ["csv — CSV File Reading and Writing"] })
            .Digest(Profile(), Now));
        Assert.NotEqual(digest, (snapshot with { RetrievedUtc = Retrieved.AddSeconds(1) })
            .Digest(Profile(), Now));
    }

    [Fact]
    public void A_snapshot_says_plainly_which_version_it_is_for()
    {
        var snapshot = Snapshot();
        Assert.True(snapshot.Matches(DocumentationLanguage.Python, "3.13.1"));
        Assert.False(snapshot.Matches(DocumentationLanguage.Python, "3.12"));
        Assert.False(snapshot.Matches(DocumentationLanguage.Rust, "3.13.1"));
        Assert.False(snapshot.Matches(DocumentationLanguage.Python, null));
    }

    [Fact]
    public void A_framework_snapshot_binds_the_exact_framework_profile()
    {
        var profile = ReactProfile;
        var snapshot = ReactSnapshot(profile);

        snapshot.Require(profile, Now);
        Assert.True(snapshot.Digest(profile, Now).Length == Sha256Hex.Length);
        Assert.Throws<DomainException>(() => (snapshot with { Framework = null, FrameworkVersion = null })
            .Require(profile, Now));
        Assert.Throws<DomainException>(() => snapshot.Require(Profile(), Now));
    }

    private static DocumentationSnapshot ReactSnapshot(DocumentationProfile profile) => new(
        DocumentationLanguage.JavaScript, "ES2024", profile.ProfileId, profile.ProfileVersion,
        profile.Digest(), "https://react.dev/reference/useEffect", "https://react.dev/reference/useEffect",
        Retrieved, Sha256Hex.Of("react useEffect reference").Value, "19.3.1", ["useEffect"],
        profile.Authority, profile.Stability, profile.License, DocumentationCacheStatus.Fetched,
        profile.ParserVersion, profile.ChunkerVersion, profile.Framework, profile.FrameworkVersion);

    private static DocumentationProfile ReactProfile => new DocumentationProfile(
        "react-best-practices", 1, DocumentationLanguage.JavaScript, "ES2015", null,
        DocumentationAuthority.OfficialEcosystem, DocumentationStability.Stable, "react.dev", false, 0,
        ["/blog/", "/learn/", "/reference/"], "text/html", "React license terms",
        DocumentationHtml.ParserVersion, DocumentationPage.ChunkerVersion, 524_288, 8,
        DocumentationFramework.React, "19.3.1").Require();
}
