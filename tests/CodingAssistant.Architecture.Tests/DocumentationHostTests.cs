using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain.Knowledge;

namespace CodingAssistant.Architecture.Tests;

/// <summary>
/// The pinned profiles and the security document have to say the same thing. They are changed in
/// different places by different hands, so the coupling is a test rather than a convention.
/// </summary>
public sealed class DocumentationHostTests
{
    private static readonly string Security =
        File.ReadAllText(Path.Combine(Repository.Root, "docs", "SECURITY.md"));

    private const string Section = "## Documentation opened from the web";

    [Fact]
    public void The_security_document_names_every_host_a_profile_would_open()
    {
        Assert.Contains(Section, Security, StringComparison.Ordinal);
        var section = Security[Security.IndexOf(Section, StringComparison.Ordinal)..];
        var end = section.IndexOf("\n## ", StringComparison.Ordinal);
        section = end < 0 ? section : section[..end];

        foreach (var profile in DocumentationSourceRegistry.All)
        {
            Assert.Contains("`https://" + profile.Host + "`", section, StringComparison.Ordinal);
            foreach (var prefix in profile.PathPrefixes)
            {
                Assert.Contains("`" + prefix + "`", section, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_limits_in_the_document_are_the_limits_the_profiles_carry()
    {
        var section = Security[Security.IndexOf(Section, StringComparison.Ordinal)..];
        foreach (var profile in DocumentationSourceRegistry.All)
        {
            Assert.Contains(profile.MaximumFetchBytes.ToString("N0", System.Globalization.CultureInfo.InvariantCulture),
                section, StringComparison.Ordinal);
            Assert.Contains("at most " + profile.MaximumPagesPerFetch + " pages", section, StringComparison.Ordinal);
            Assert.Contains("`" + profile.ContentType + "`", section, StringComparison.Ordinal);
        }

        // And the deadline the fetcher actually waits, which bounds one page and not the whole click.
        Assert.Contains("30 seconds for each", section, StringComparison.Ordinal);
        Assert.Contains("bounds a page and not the click", section, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_hosts_the_document_names_are_pinned_at_all()
    {
        var section = Security[Security.IndexOf(Section, StringComparison.Ordinal)..];
        // A third host added to the registry has to be argued for in the document, in the same change.
        Assert.Equal(["developer.mozilla.org", "doc.rust-lang.org", "docs.python.org", "docs.unity3d.com",
            "ecma-international.org", "learn.microsoft.com", "react.dev", "www.typescriptlang.org"],
            DocumentationSourceRegistry.All.Select(profile => profile.Host).Distinct(StringComparer.Ordinal).Order());
        Assert.All(DocumentationSourceRegistry.All, profile => Assert.Contains(profile.Language,
            new[] { DocumentationLanguage.Python, DocumentationLanguage.CSharp, DocumentationLanguage.JavaScript,
                DocumentationLanguage.Rust, DocumentationLanguage.TypeScript }));

        // Each host serves one language, so a citation's host and its language can never disagree.
        Assert.All(DocumentationSourceRegistry.All.GroupBy(profile => profile.Host, StringComparer.Ordinal),
            host => Assert.Single(host.Select(profile => profile.Language).Distinct()));

        // And the document says in which rank MDN is pinned, because that is the claim that would be
        // easiest to quietly raise.
        Assert.Contains("approved third party, not as a specification", section, StringComparison.Ordinal);
        Assert.All(DocumentationSourceRegistry.For(DocumentationLanguage.JavaScript, "ES2024")
            .Where(profile => profile.Host == "developer.mozilla.org"), profile =>
            Assert.Equal(DocumentationAuthority.ApprovedThirdParty, profile.Authority));
    }
}
