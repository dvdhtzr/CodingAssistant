using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Application.Tests;

/// <summary>
/// The whole offline path: a checked-in page, read into passages, bound to snapshots of a registry
/// profile. Nothing fetches; the pages are files beside the tests.
/// </summary>
public sealed class DocumentationPipelineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Retrieved = new(2026, 12, 23, 11, 0, 0, TimeSpan.Zero);

    private static IReadOnlyList<DocumentationSnapshot> Snapshots(string profileId, string fixture,
        string version, string url, string documentVersion, DocumentationCacheStatus status =
            DocumentationCacheStatus.Fetched) =>
        DocumentationPage.Snapshots(DocumentationSourceRegistry.Find(profileId), version, url, documentVersion,
            DocumentationPage.Excerpts(DocumentationFixtures.Page(fixture)), Retrieved, status, Now);

    [Fact]
    public void A_library_page_becomes_snapshots_of_the_profile_that_covers_it()
    {
        var snapshots = Snapshots(DocumentationSourceRegistry.Find("python-library-reference").ProfileId,
            DocumentationFixtures.CsvLibrary, "3.13.1", "https://docs.python.org/3.13/library/csv.html", "3.13.1");

        Assert.NotEmpty(snapshots);
        Assert.All(snapshots, snapshot =>
        {
            snapshot.Require(DocumentationSourceRegistry.Find("python-library-reference"), Now);
            Assert.Equal("https://docs.python.org/3.13/library/csv.html", snapshot.CanonicalUrl);
            Assert.Equal(DocumentationAuthority.NormativeReference, snapshot.Authority);
            Assert.Equal(DocumentationHtml.ParserVersion, snapshot.ParserVersion);
            Assert.Equal(DocumentationPage.ChunkerVersion, snapshot.ChunkerVersion);
            Assert.True(snapshot.Matches(DocumentationLanguage.Python, "3.13.1"));
            Assert.NotEmpty(snapshot.HeadingPath);
        });

        // Each passage is its own immutable snapshot: same page, same heading, different text.
        Assert.Equal(snapshots.Count, snapshots.Select(s => s.ContentSha256).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(snapshots.Count,
            snapshots.Select(s => s.Digest(DocumentationSourceRegistry.Find("python-library-reference"), Now))
                .Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void A_tutorial_page_keeps_the_authority_of_a_tutorial()
    {
        var snapshots = Snapshots("python-tutorial", DocumentationFixtures.TutorialInput, "3.13.1",
            "https://docs.python.org/3.13/tutorial/inputoutput.html", "3.13.1");
        Assert.All(snapshots, snapshot =>
            Assert.Equal(DocumentationAuthority.OfficialGuide, snapshot.Authority));

        // The same page under the reference profile is refused: a profile covers the paths it declares.
        Assert.Throws<DomainException>(() => Snapshots("python-library-reference",
            DocumentationFixtures.TutorialInput, "3.13.1",
            "https://docs.python.org/3.13/tutorial/inputoutput.html", "3.13.1"));
    }

    [Fact]
    public void A_page_for_an_older_version_says_so_instead_of_passing_as_current()
    {
        var snapshots = Snapshots("python-whatsnew", DocumentationFixtures.OutdatedAdvice, "3.9",
            "https://docs.python.org/3.9/whatsnew/3.9.html", "3.9.18");

        Assert.All(snapshots, snapshot =>
        {
            Assert.True(snapshot.Matches(DocumentationLanguage.Python, "3.9"));

            // The mismatch a packet has to report: this is not documentation for 3.13.
            Assert.False(snapshot.Matches(DocumentationLanguage.Python, "3.13.1"));
            Assert.Equal("3.9.18", snapshot.DocumentVersion);
        });

        // The address of one version cannot be filed under another.
        Assert.Throws<DomainException>(() => Snapshots("python-whatsnew", DocumentationFixtures.OutdatedAdvice,
            "3.13.1", "https://docs.python.org/3.9/whatsnew/3.9.html", "3.9.18"));
    }

    [Fact]
    public void A_page_that_gives_orders_produces_ordinary_passages_and_no_authority()
    {
        var profile = DocumentationSourceRegistry.Find("python-library-reference");
        var excerpts = DocumentationPage.Excerpts(
            DocumentationFixtures.Page(DocumentationFixtures.InstructionBearing));
        var snapshots = DocumentationPage.Snapshots(profile, "3.13.1",
            "https://docs.python.org/3.13/library/pathlib.html", "3.13.1", excerpts, Retrieved,
            DocumentationCacheStatus.Fetched, Now);

        // Its instructions change nothing: the authority is the profile's, not the page's.
        Assert.All(snapshots, snapshot =>
        {
            Assert.Equal(profile.Authority, snapshot.Authority);
            Assert.Equal(profile.License, snapshot.License);
            Assert.Equal("https://docs.python.org/3.13/library/pathlib.html", snapshot.CanonicalUrl);
        });

        // And it is still only text, which the owner approves one passage at a time.
        var draft = DocumentationPage.Draft(ProjectId.New(), HexId.New(), Assert.Single(excerpts),
            "nomic-embed-text:v1.5",
            Sha256Hex.Of("model").Value);
        Assert.StartsWith("APPROVE KNOWLEDGE ", KnowledgeSourceApproval.Preview(draft).Confirmation,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_page_shaped_like_mdn_reads_as_passages_of_its_own_reference()
    {
        var profile = DocumentationSourceRegistry.Find("mdn-javascript-reference");
        const string url = "https://developer.mozilla.org/en-US/docs/Web/JavaScript/Reference/Global_Objects/Array/at";
        var excerpts = DocumentationPage.Excerpts(DocumentationFixtures.Page(DocumentationFixtures.ArrayAt));

        // The page is nothing like python.org's: breadcrumbs, a sidebar, a baseline note and a
        // compatibility table. The reader still yields passages under the page's own headings.
        Assert.NotEmpty(excerpts);
        Assert.All(excerpts, excerpt => Assert.Equal("Array.prototype.at() - JavaScript | MDN",
            excerpt.HeadingPath[0]));
        var returns = Assert.Single(excerpts, excerpt => excerpt.Text.Contains("Always returns undefined",
            StringComparison.Ordinal));
        Assert.Contains("Return value", returns.HeadingPath, StringComparer.Ordinal);

        // The example's code is text in the passage, and the page's script and style never are.
        Assert.Contains(excerpts, excerpt => excerpt.Text.Contains("cart.at(-1)", StringComparison.Ordinal));
        Assert.All(excerpts, excerpt =>
        {
            Assert.DoesNotContain("mdnAnalytics", excerpt.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("display: none", excerpt.Text, StringComparison.Ordinal);
        });

        // A snapshot of it carries MDN's rank and the edition the owner said the project targets,
        // which this host never states in a path.
        var snapshots = DocumentationPage.Snapshots(profile, "ES2024", url, "ES2024", excerpts, Retrieved,
            DocumentationCacheStatus.Fetched, Now);
        Assert.All(snapshots, snapshot =>
        {
            Assert.Equal(DocumentationAuthority.ApprovedThirdParty, snapshot.Authority);
            Assert.Equal("ES2024", snapshot.DocumentVersion);
            Assert.Equal(url, snapshot.CanonicalUrl);
        });
    }

    [Fact]
    public void A_typescript_handbook_fixture_is_bound_to_the_declared_language_version()
    {
        var profile = DocumentationSourceRegistry.Find("typescript-handbook");
        const string url = "https://www.typescriptlang.org/docs/handbook/2/mapped-types.html";
        var excerpts = DocumentationPage.Excerpts(DocumentationFixtures.Page(
            DocumentationFixtures.TypeScriptMappedTypes));

        Assert.Contains(excerpts, excerpt => excerpt.Text.Contains("keyof Type", StringComparison.Ordinal));
        Assert.All(excerpts, excerpt => Assert.Equal("Mapped Types - TypeScript Handbook",
            excerpt.HeadingPath[0]));

        var snapshots = DocumentationPage.Snapshots(profile, "5.9", url, "5.9", excerpts, Retrieved,
            DocumentationCacheStatus.Cached, Now);
        Assert.All(snapshots, snapshot =>
        {
            Assert.Equal(DocumentationLanguage.TypeScript, snapshot.Language);
            Assert.Equal("5.9", snapshot.LanguageVersion);
            Assert.Equal("5.9", snapshot.DocumentVersion);
            Assert.Equal(DocumentationAuthority.OfficialGuide, snapshot.Authority);
            Assert.Equal(url, snapshot.CanonicalUrl);
            Assert.True(snapshot.Matches(DocumentationLanguage.TypeScript, "5.9"));
            Assert.NotEqual(snapshot.Digest(profile, Now), (snapshot with
            {
                LanguageVersion = "5.8",
                CanonicalUrl = "https://www.typescriptlang.org/docs/handbook/2/mapped-types.html"
            }).Digest(profile, Now));
        });

        Assert.Empty(DocumentationSourceRegistry.For(DocumentationLanguage.TypeScript, "3.9"));
        Assert.Throws<DomainException>(() => DocumentationPage.Snapshots(profile, "5.9",
            "https://www.typescriptlang.org/reference/mapped-types.html", "5.9", excerpts, Retrieved,
            DocumentationCacheStatus.Cached, Now));
    }

    [Fact]
    public void A_react_fixture_keeps_framework_version_and_citation_provenance_separate_from_javascript()
    {
        var profile = DocumentationSourceRegistry.Find("react-best-practices");
        const string url = "https://react.dev/reference/react/useEffect";
        var excerpts = DocumentationPage.Excerpts(DocumentationFixtures.Page(
            DocumentationFixtures.ReactUseEffect));
        var snapshots = DocumentationPage.Snapshots(profile, "ES2024", url, "19.3.1", excerpts, Retrieved,
            DocumentationCacheStatus.Cached, Now);

        Assert.Contains(snapshots, snapshot => snapshot.HeadingPath.Contains("Specifying reactive dependencies",
            StringComparer.Ordinal));
        Assert.All(snapshots, snapshot =>
        {
            Assert.Equal(DocumentationLanguage.JavaScript, snapshot.Language);
            Assert.Equal(DocumentationFramework.React, snapshot.Framework);
            Assert.Equal("19.3.1", snapshot.FrameworkVersion);
            Assert.Equal(DocumentationAuthority.OfficialEcosystem, snapshot.Authority);
            Assert.Equal("19.3.1", snapshot.DocumentVersion);
        });

        var reference = DocumentationApproval.Reference(new KnowledgeProvenance(
            KnowledgeOrigin.AuthoritativeDocumentation, KnowledgeClaim.Reference,
            url, "19.3.1 @ " + snapshots[0].ContentSha256[..16] + " (react-best-practices v1)",
            "React license terms", DateOnly.FromDateTime(Now.UtcDateTime),
            DateOnly.FromDateTime(Now.UtcDateTime.AddDays(DocumentationApproval.ReviewDays)),
            "Framework guidance", [KnowledgePurpose.Implementation],
            [new KnowledgeEvidencePointer(7, Sha256Hex.Of("read event").Value)],
            snapshots[0].Digest(profile, Now)));

        Assert.Equal("react-best-practices", reference.ProfileId);
        Assert.Equal("19.3.1", reference.DocumentVersion);
        Assert.Equal(url, reference.Locator);
        Assert.Throws<DomainException>(() => DocumentationPage.Snapshots(profile, "ES2024", url, "19.2.0",
            excerpts, Retrieved, DocumentationCacheStatus.Cached, Now));
    }

    [Fact]
    public void A_cached_passage_is_the_same_documentation_as_a_fetched_one()
    {
        var profile = DocumentationSourceRegistry.Find("python-library-reference");
        const string url = "https://docs.python.org/3.13/library/csv.html";
        var fetched = Snapshots(profile.ProfileId, DocumentationFixtures.CsvLibrary, "3.13.1", url, "3.13.1");
        var cached = Snapshots(profile.ProfileId, DocumentationFixtures.CsvLibrary, "3.13.1", url, "3.13.1",
            DocumentationCacheStatus.Cached);

        Assert.Equal([.. fetched.Select(s => s.Digest(profile, Now))],
            [.. cached.Select(s => s.Digest(profile, Now))]);
        Assert.Equal(DocumentationCacheStatus.Cached, cached[0].CacheStatus);
    }
}
