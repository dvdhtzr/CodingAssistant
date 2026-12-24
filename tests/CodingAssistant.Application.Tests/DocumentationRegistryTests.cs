using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;

namespace CodingAssistant.Application.Tests;

public sealed class DocumentationRegistryTests
{
    [Fact]
    public void Every_profile_in_the_registry_is_valid_and_ordered()
    {
        var all = DocumentationSourceRegistry.All;
        Assert.NotEmpty(all);
        Assert.All(all, profile => Assert.Same(profile, profile.Require()));
        Assert.Equal([.. all.Select(p => p.ProfileId).Order(StringComparer.Ordinal)],
            all.Select(p => p.ProfileId));
        Assert.Equal(all.Count, all.Select(p => p.ProfileId).Distinct(StringComparer.Ordinal).Count());
        Assert.Same(all, DocumentationSourceRegistry.All);
    }

    [Fact]
    public void No_profile_admits_general_web_content_or_an_unexpected_host()
    {
        Assert.All(DocumentationSourceRegistry.All, profile =>
        {
            Assert.True(DocumentationTrust.IsAdmissible(profile.Authority));
            Assert.Equal(DocumentationStability.Stable, profile.Stability);
            Assert.Equal("text/html", profile.ContentType);
            Assert.Contains(profile.Host, new[] { "docs.python.org" });
        });
    }

    [Fact]
    public void The_registry_serves_python_by_version_and_nothing_else_yet()
    {
        Assert.Equal([DocumentationLanguage.Python], DocumentationSourceRegistry.Languages());
        var supported = DocumentationSourceRegistry.For(DocumentationLanguage.Python, "3.13");
        Assert.Equal(DocumentationSourceRegistry.All.Count, supported.Count);

        // Strongest authority first, so that a packet can keep the order the owner approved.
        Assert.Equal([.. supported.Select(p => DocumentationTrust.Rank(p.Authority))],
            [.. supported.Select(p => DocumentationTrust.Rank(p.Authority)).Order()]);
        Assert.Equal(DocumentationAuthority.NormativeReference, supported[0].Authority);

        Assert.Empty(DocumentationSourceRegistry.For(DocumentationLanguage.Python, "3.8"));
        Assert.Empty(DocumentationSourceRegistry.For(DocumentationLanguage.Rust, "1.83.0"));
        Assert.Empty(DocumentationSourceRegistry.For(DocumentationLanguage.Python, "latest"));
        Assert.Empty(DocumentationSourceRegistry.For(DocumentationLanguage.Python, null));
    }

    [Fact]
    public void A_profile_is_found_only_by_the_exact_id_it_was_reviewed_under()
    {
        var profile = DocumentationSourceRegistry.Find("python-library-reference");
        Assert.Equal(DocumentationAuthority.NormativeReference, profile.Authority);
        Assert.Equal(["/library/"], profile.PathPrefixes);
        Assert.Equal(ErrorCode.NotFound,
            Assert.Throws<DomainException>(() => DocumentationSourceRegistry.Find("python-library")).Error);
        Assert.Throws<DomainException>(() => DocumentationSourceRegistry.Find(null));
        Assert.Throws<DomainException>(() => DocumentationSourceRegistry.Find("PYTHON-LIBRARY-REFERENCE"));
    }

    [Fact]
    public void The_tutorial_and_the_reference_do_not_share_an_authority_level()
    {
        Assert.Equal(DocumentationAuthority.OfficialGuide,
            DocumentationSourceRegistry.Find("python-tutorial").Authority);
        Assert.Equal(DocumentationAuthority.NormativeReference,
            DocumentationSourceRegistry.Find("python-language-reference").Authority);
        Assert.Equal(DocumentationAuthority.OfficialEcosystem,
            DocumentationSourceRegistry.Find("python-using").Authority);
        Assert.True(DocumentationTrust.Disagreement(
            DocumentationSourceRegistry.Find("python-tutorial").Authority,
            DocumentationSourceRegistry.Find("python-language-reference").Authority));
    }

    [Fact]
    public void A_registry_profile_canonicalizes_a_real_documentation_address()
    {
        var profile = DocumentationSourceRegistry.Find("python-library-reference");
        const string url = "https://docs.python.org/3.13/library/csv.html";
        Assert.Equal(url, DocumentationPath.Canonical(profile, "3.13.1", url));
        Assert.Throws<DomainException>(() => DocumentationPath.Canonical(profile, "3.13.1",
            "https://docs.python.org/3.13/tutorial/inputoutput.html"));
    }
}
