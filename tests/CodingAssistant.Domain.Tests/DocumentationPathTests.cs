using CodingAssistant.Domain.Knowledge;

namespace CodingAssistant.Domain.Tests;

public sealed class DocumentationPathTests
{
    private const string Version = "3.13.1";

    private static DocumentationProfile Profile() => DocumentationProfileTests.Profile();

    [Fact]
    public void A_page_of_the_profile_canonicalizes_to_itself()
    {
        const string url = "https://docs.python.org/3.13/library/csv.html";
        Assert.Equal(url, DocumentationPath.Canonical(Profile(), Version, url));
        Assert.True(DocumentationPath.IsCanonical(Profile(), Version, url));
        Assert.Equal(url, DocumentationPath.Canonical(Profile(), "3.13", url));
    }

    [Fact]
    public void A_host_written_differently_is_the_same_address_but_not_the_canonical_one()
    {
        const string shouted = "https://DOCS.PYTHON.ORG/3.13/library/csv.html";
        Assert.Equal("https://docs.python.org/3.13/library/csv.html",
            DocumentationPath.Canonical(Profile(), Version, shouted));
        Assert.False(DocumentationPath.IsCanonical(Profile(), Version, shouted));
    }

    [Theory]
    // Another scheme, another host, a port, credentials, a query or a fragment.
    [InlineData("http://docs.python.org/3.13/library/csv.html")]
    [InlineData("https://docs.python.org:8443/3.13/library/csv.html")]
    [InlineData("https://user@docs.python.org/3.13/library/csv.html")]
    [InlineData("https://docs.python.org/3.13/library/csv.html?utm=1")]
    [InlineData("https://docs.python.org/3.13/library/csv.html#reader")]
    [InlineData("https://docs.python.org.example.com/3.13/library/csv.html")]
    [InlineData("https://evil.example.com/3.13/library/csv.html")]
    // Traversal, escaping, backslashes and empty segments.
    [InlineData("https://docs.python.org/3.13/library/../../etc/passwd")]
    [InlineData("https://docs.python.org/3.13/library/%2e%2e/secrets.html")]
    [InlineData("https://docs.python.org/3.13/library//csv.html")]
    [InlineData("https://docs.python.org/3.13/library/csv%20copy.html")]
    // A page the profile does not cover, and no page at all.
    [InlineData("https://docs.python.org/3.13/howto/logging.html")]
    [InlineData("https://docs.python.org/3.13/")]
    [InlineData("https://docs.python.org/")]
    // The version segment of another version.
    [InlineData("https://docs.python.org/3.12/library/csv.html")]
    [InlineData("https://docs.python.org/library/csv.html")]
    [InlineData("/3.13/library/csv.html")]
    public void Anything_else_is_refused(string url)
    {
        Assert.Throws<DomainException>(() => DocumentationPath.Canonical(Profile(), Version, url));
        Assert.False(DocumentationPath.IsCanonical(Profile(), Version, url));
    }

    [Fact]
    public void A_version_the_profile_does_not_serve_has_no_address_at_all()
    {
        Assert.Equal(ErrorCode.InvalidVersion, Assert.Throws<DomainException>(() => DocumentationPath.Canonical(
            Profile(), "3.8", "https://docs.python.org/3.8/library/csv.html")).Error);
        Assert.Equal(ErrorCode.InvalidVersion, Assert.Throws<DomainException>(() => DocumentationPath.Canonical(
            Profile(), null, "https://docs.python.org/3.13/library/csv.html")).Error);
    }

    [Fact]
    public void A_site_that_does_not_version_its_paths_is_read_from_the_root()
    {
        var profile = (Profile() with
        {
            ProfileId = "csharp-language-reference",
            Language = DocumentationLanguage.CSharp,
            MinimumVersion = "8.0",
            Host = "learn.microsoft.com",
            VersionInPath = false,
            VersionPathComponents = 0,
            PathPrefixes = ["/dotnet/csharp/"],
        }).Require();
        const string url = "https://learn.microsoft.com/dotnet/csharp/language-reference/keywords.html";
        Assert.Equal(url, DocumentationPath.Canonical(profile, "13.0", url));
        // The version still has to be one the profile serves, even where the path never shows it.
        Assert.Throws<DomainException>(() => DocumentationPath.Canonical(profile, "7.0", url));
        Assert.Throws<DomainException>(() => DocumentationPath.Canonical(profile, "13.0",
            "https://learn.microsoft.com/dotnet/fsharp/index.html"));
    }

    [Fact]
    public void A_url_longer_than_the_limit_is_refused()
    {
        var tooLong = "https://docs.python.org/3.13/library/" + new string('a', DocumentationPath.MaximumUrlLength) + ".html";
        Assert.Throws<DomainException>(() => DocumentationPath.Canonical(Profile(), Version, tooLong));
    }
}
