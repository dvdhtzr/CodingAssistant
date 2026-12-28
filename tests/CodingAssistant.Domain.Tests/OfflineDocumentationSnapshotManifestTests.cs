using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class OfflineDocumentationSnapshotManifestTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Manifest_requires_exact_profile_url_parser_and_bounded_content_metadata()
    {
        var profile = PythonLibrary;
        var manifest = Manifest(profile);

        Assert.Same(manifest, manifest.Require(profile, Now));
        Assert.True(Sha256Hex.IsValid(manifest.Digest(profile, Now)));
        Assert.NotEqual(manifest.Digest(profile, Now),
            (manifest with { ContentSha256 = Sha256Hex.Of("changed").Value }).Digest(profile, Now));

        Assert.Throws<DomainException>(() => (manifest with { ProfileSha256 = Sha256Hex.Of("other").Value })
            .Require(profile, Now));
        Assert.Throws<DomainException>(() => (manifest with { CanonicalUrl = "https://docs.python.org/3.13/library/csv.html?x=1" })
            .Require(profile, Now));
        Assert.Throws<DomainException>(() => (manifest with { ContentLength = profile.MaximumFetchBytes + 1 })
            .Require(profile, Now));
        Assert.Throws<DomainException>(() => (manifest with { ParserVersion = "different-parser" })
            .Require(profile, Now));
    }

    [Fact]
    public void Manifest_rejects_future_or_subsecond_read_times()
    {
        var profile = PythonLibrary;
        var manifest = Manifest(profile);

        Assert.Throws<DomainException>(() => (manifest with { RetrievedUtc = Now.AddSeconds(1) })
            .Require(profile, Now));
        Assert.Throws<DomainException>(() => (manifest with { RetrievedUtc = Now.AddTicks(1) })
            .Require(profile, Now));
    }

    [Fact]
    public void Manifest_readback_accepts_only_its_canonical_serialized_form()
    {
        var profile = PythonLibrary;
        var manifest = Manifest(profile);
        var json = OfflineDocumentationSnapshotManifest.Serialize(manifest, profile, Now);

        var digest = manifest.Digest(profile, Now);
        var read = OfflineDocumentationSnapshotManifest.Read(json, profile, Now, digest);

        Assert.Equal(manifest, read);
        Assert.Equal(json, OfflineDocumentationSnapshotManifest.Serialize(read, profile, Now));
        Assert.Throws<DomainException>(() => OfflineDocumentationSnapshotManifest.Read(
            json.Replace("\"contentLength\":12", "\"contentLength\":13", StringComparison.Ordinal),
            profile, Now, digest));
        Assert.Throws<DomainException>(() => OfflineDocumentationSnapshotManifest.Read(
            json.Insert(1, "\"unexpected\":1,"), profile, Now, digest));
        Assert.Throws<DomainException>(() => OfflineDocumentationSnapshotManifest.Read(
            json, profile, Now, Sha256Hex.Of("wrong manifest").Value));
    }

    [Fact]
    public void React_manifest_requires_a_javascript_layer_and_valid_framework_version()
    {
        var profile = ReactProfile;
        var manifest = ReactManifest(profile);

        Assert.Same(manifest, manifest.Require(profile, Now));
        Assert.Throws<DomainException>(() => (manifest with { Framework = null, FrameworkVersion = null })
            .Require(profile, Now));
        Assert.Throws<DomainException>(() => (manifest with { FrameworkVersion = "18.3.0" })
            .Require(profile, Now));
        Assert.Throws<DomainException>(() => manifest.Require(
            new DocumentationProfile(
                "mdn-javascript-reference", 1, DocumentationLanguage.JavaScript, "ES2015", null,
                DocumentationAuthority.ApprovedThirdParty, DocumentationStability.Stable,
                "developer.mozilla.org", false, 0, ["/en-US/docs/Web/JavaScript/"], "text/html",
                "CC-BY-SA 2.5 for text, CC0 1.0 for code samples", DocumentationHtml.ParserVersion,
                DocumentationPage.ChunkerVersion, 524_288, 8).Require(), Now));
    }

    [Fact]
    public void Unity_manifest_binds_the_csharp_layer_exact_editor_version_and_reviewed_path()
    {
        var profile = UnityManualProfile;
        var manifest = UnityManifest(profile);

        Assert.Same(manifest, manifest.Require(profile, Now));
        Assert.True(Sha256Hex.IsValid(manifest.Digest(profile, Now)));
        Assert.Throws<DomainException>(() => (manifest with { FrameworkVersion = "6000.0.2f1" })
            .Require(profile, Now));
        Assert.Throws<DomainException>(() => (manifest with
        {
            CanonicalUrl = "https://docs.unity3d.com/6000.7/Documentation/ScriptReference/MonoBehaviour.html"
        }).Require(profile, Now));
        Assert.Throws<DomainException>(() => manifest.Require(
            profile with { FrameworkVersion = "6000.0.2f1" }, Now));
    }

    private static OfflineDocumentationSnapshotManifest Manifest(DocumentationProfile profile) =>
        new(profile.ProfileId, profile.ProfileVersion, profile.Digest(), profile.Language, "3.13",
            "https://docs.python.org/3.13/library/csv.html", "3.13",
            Sha256Hex.Of("csv reference").Value, 12, profile.ContentType,
            Now.AddSeconds(-1), profile.ParserVersion, profile.ChunkerVersion);

    private static DocumentationProfile PythonLibrary => new DocumentationProfile(
        "python-library-reference", 1, DocumentationLanguage.Python, "3.9", null,
        DocumentationAuthority.NormativeReference, DocumentationStability.Stable, "docs.python.org",
        true, 2, ["/library/"], "text/html", "Python Software Foundation License v2",
        DocumentationHtml.ParserVersion, DocumentationPage.ChunkerVersion, 524_288, 8).Require();

    private static OfflineDocumentationSnapshotManifest ReactManifest(DocumentationProfile profile) =>
        new(profile.ProfileId, profile.ProfileVersion, profile.Digest(), profile.Language, "ES2024",
            "https://react.dev/reference/useEffect", "19.3.1", Sha256Hex.Of("react reference").Value,
            14, profile.ContentType, Now.AddSeconds(-1), profile.ParserVersion, profile.ChunkerVersion,
            DocumentationFramework.React, "19.3.1");

    private static DocumentationProfile ReactProfile => new DocumentationProfile(
        "react-best-practices", 1, DocumentationLanguage.JavaScript, "ES2015", null,
        DocumentationAuthority.OfficialEcosystem, DocumentationStability.Stable, "react.dev", false, 0,
        ["/blog/", "/learn/", "/reference/"], "text/html", "React license terms",
        DocumentationHtml.ParserVersion, DocumentationPage.ChunkerVersion, 524_288, 8,
        DocumentationFramework.React, "19.3.1").Require();

    private static OfflineDocumentationSnapshotManifest UnityManifest(DocumentationProfile profile) =>
        new(profile.ProfileId, profile.ProfileVersion, profile.Digest(), profile.Language, "12",
            "https://docs.unity3d.com/6000.7/Documentation/Manual/MonoBehaviour.html", "6000.7.1f1",
            Sha256Hex.Of("unity manual").Value, 18, profile.ContentType, Now.AddSeconds(-1),
            profile.ParserVersion, profile.ChunkerVersion, DocumentationFramework.Unity, "6000.7.1f1");

    private static DocumentationProfile UnityManualProfile => new DocumentationProfile(
        "unity-manual", 1, DocumentationLanguage.CSharp, "12", null,
        DocumentationAuthority.OfficialGuide, DocumentationStability.Stable, "docs.unity3d.com", false, 0,
        ["/6000.7/Documentation/Manual/"], "text/html", "Unity Documentation Terms of Use",
        DocumentationHtml.ParserVersion, DocumentationPage.ChunkerVersion, 524_288, 8,
        DocumentationFramework.Unity, "6000.7.1f1").Require();
}
