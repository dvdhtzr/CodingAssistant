using CodingAssistant.Domain.Knowledge;

namespace CodingAssistant.Domain.Tests;

public sealed class DocumentationProfileTests
{
    internal static DocumentationProfile Profile() => new(
        "python-library-reference", 1, DocumentationLanguage.Python, "3.9", null,
        DocumentationAuthority.NormativeReference, DocumentationStability.Stable,
        "docs.python.org", VersionInPath: true, VersionPathComponents: 2, ["/library/"], "text/html",
        "Python Software Foundation License v2", "html-text.1", "heading-chunker.1", 524_288, 8);

    private static IReadOnlyList<DocumentationProfile> Invalid() =>
    [
        Profile() with { ProfileId = "" },
        Profile() with { ProfileId = "Python-Library" },
        Profile() with { ProfileId = "-python" },
        Profile() with { ProfileId = "python--library" },
        Profile() with { ProfileVersion = 0 },
        Profile() with { Language = (DocumentationLanguage)9 },
        Profile() with { Stability = (DocumentationStability)5 },
        Profile() with { MinimumVersion = "latest" },
        Profile() with { MinimumVersion = "3.13", MaximumVersion = "3.9" },
        Profile() with { VersionInPath = false },
        Profile() with { VersionPathComponents = 0 },
        Profile() with { VersionPathComponents = 4 },
        Profile() with { Host = "DOCS.PYTHON.ORG" },
        Profile() with { Host = "localhost" },
        Profile() with { Host = "docs.python.org." },
        Profile() with { Host = "127.0.0.1" },
        Profile() with { PathPrefixes = [] },
        Profile() with { PathPrefixes = ["library/"] },
        Profile() with { PathPrefixes = ["/library"] },
        Profile() with { PathPrefixes = ["/library/", "/howto/"] },
        Profile() with { PathPrefixes = ["/library/", "/library/"] },
        Profile() with { PathPrefixes = ["/library/", "/library/csv/"] },
        Profile() with { PathPrefixes = ["/../"] },
        Profile() with { ContentType = "application/json" },
        Profile() with { License = "" },
        Profile() with { ParserVersion = "html text 1" },
        Profile() with { ChunkerVersion = "" },
        Profile() with { MaximumFetchBytes = 1_024 },
        Profile() with { MaximumFetchBytes = 8_388_608 },
        Profile() with { MaximumPagesPerFetch = 0 },
        Profile() with { MaximumPagesPerFetch = 65 },
        Profile() with { Framework = DocumentationFramework.React },
        Profile() with { Framework = DocumentationFramework.React, FrameworkVersion = "18.3.0" },
    ];

    [Fact]
    public void A_reviewed_profile_is_accepted_and_binds_to_its_own_digest()
    {
        var profile = Profile();
        Assert.Same(profile, profile.Require());
        Assert.Equal(profile.Digest(), Profile().Digest());
        Assert.NotEqual(profile.Digest(), (profile with { ProfileVersion = 2 }).Digest());
        Assert.NotEqual(profile.Digest(), (profile with { PathPrefixes = ["/reference/"] }).Digest());
        Assert.NotEqual(profile.Digest(), (profile with { MaximumFetchBytes = 65_536 }).Digest());
    }

    [Fact]
    public void A_profile_that_breaks_any_rule_is_refused()
    {
        Assert.All(Invalid(), profile =>
        {
            var error = Assert.Throws<DomainException>(() => profile.Require()).Error;
            Assert.Contains(error, new[] { ErrorCode.InvalidProfile, ErrorCode.InvalidVersion });
            Assert.Throws<DomainException>(profile.Digest);
        });
    }

    [Fact]
    public void General_web_content_cannot_be_a_profile()
    {
        var profile = Profile() with { Authority = DocumentationAuthority.UntrustedWeb };
        Assert.Equal(ErrorCode.InvalidProfile, Assert.Throws<DomainException>(() => profile.Require()).Error);
        Assert.False(DocumentationTrust.IsAdmissible(DocumentationAuthority.UntrustedWeb));
        Assert.Throws<DomainException>(() => DocumentationTrust.Require((DocumentationAuthority)42));
    }

    [Fact]
    public void Authority_orders_without_hiding_the_weaker_source()
    {
        Assert.Equal(0, DocumentationTrust.Rank(DocumentationAuthority.NormativeReference));
        Assert.True(DocumentationTrust.Rank(DocumentationAuthority.NormativeReference) <
            DocumentationTrust.Rank(DocumentationAuthority.OfficialGuide));
        Assert.True(DocumentationTrust.Rank(DocumentationAuthority.OfficialGuide) <
            DocumentationTrust.Rank(DocumentationAuthority.OfficialEcosystem));
        Assert.True(DocumentationTrust.Rank(DocumentationAuthority.OfficialEcosystem) <
            DocumentationTrust.Rank(DocumentationAuthority.ApprovedThirdParty));
        Assert.Equal(DocumentationAuthority.NormativeReference, DocumentationTrust.Stronger(
            DocumentationAuthority.OfficialGuide, DocumentationAuthority.NormativeReference));
        Assert.True(DocumentationTrust.Disagreement(
            DocumentationAuthority.NormativeReference, DocumentationAuthority.OfficialGuide));
        Assert.False(DocumentationTrust.Disagreement(
            DocumentationAuthority.OfficialGuide, DocumentationAuthority.OfficialGuide));
    }

    [Fact]
    public void A_profile_serves_only_the_versions_it_declares()
    {
        var profile = Profile() with { MinimumVersion = "3.9", MaximumVersion = "3.13" };
        Assert.True(profile.Serves(DocumentationLanguage.Python, "3.9"));
        Assert.True(profile.Serves(DocumentationLanguage.Python, "3.13.2"));
        Assert.False(profile.Serves(DocumentationLanguage.Python, "3.8"));
        Assert.False(profile.Serves(DocumentationLanguage.Python, "3.14"));
        Assert.False(profile.Serves(DocumentationLanguage.Rust, "3.13"));
        Assert.False(profile.Serves(DocumentationLanguage.Python, null));
        Assert.Equal("3.13", profile.Segment("3.13.2"));
        Assert.Equal(ErrorCode.InvalidVersion,
            Assert.Throws<DomainException>(() => profile.RequireServed("3.14")).Error);
    }

    [Fact]
    public void A_framework_profile_is_layered_on_javascript_and_binds_the_framework_version()
    {
        var profile = Profile() with
        {
            Language = DocumentationLanguage.JavaScript,
            MinimumVersion = "ES2015",
            Host = "react.dev",
            PathPrefixes = ["/learn/"],
            Framework = DocumentationFramework.React,
            FrameworkVersion = "19.3.1",
        };

        Assert.Same(profile, profile.Require());
        Assert.NotEqual(profile.Digest(), (profile with { FrameworkVersion = "19.3.2" }).Digest());
        Assert.Throws<DomainException>(() => (profile with { Language = DocumentationLanguage.Python })
            .Require());
    }

    [Fact]
    public void A_unity_framework_profile_is_layered_on_csharp_and_binds_the_editor_version()
    {
        var profile = Profile() with
        {
            Language = DocumentationLanguage.CSharp,
            MinimumVersion = "12",
            Host = "docs.unity3d.com",
            VersionInPath = false,
            VersionPathComponents = 0,
            PathPrefixes = ["/Manual/"],
            Framework = DocumentationFramework.Unity,
            FrameworkVersion = "6000.7.1f1",
        };

        Assert.Same(profile, profile.Require());
        Assert.NotEqual(profile.Digest(), (profile with { FrameworkVersion = "6000.0.2f1" }).Digest());
        Assert.Throws<DomainException>(() => (profile with { Language = DocumentationLanguage.JavaScript })
            .Require());
    }
}
