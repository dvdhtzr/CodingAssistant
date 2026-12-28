using CodingAssistant.Domain.Knowledge;

namespace CodingAssistant.Domain.Tests;

public sealed class DocumentationVersionTests
{
    [Theory]
    [InlineData(DocumentationLanguage.Python, "3", true)]
    [InlineData(DocumentationLanguage.Python, "3.13", true)]
    [InlineData(DocumentationLanguage.Python, "3.13.1", true)]
    [InlineData(DocumentationLanguage.Python, "3.13.1.2", false)]
    [InlineData(DocumentationLanguage.Python, "03.13", false)]
    [InlineData(DocumentationLanguage.Python, "3.13rc1", false)]
    [InlineData(DocumentationLanguage.Python, "-3.13", false)]
    [InlineData(DocumentationLanguage.Python, "latest", false)]
    [InlineData(DocumentationLanguage.Python, "", false)]
    [InlineData(DocumentationLanguage.Python, " 3.13", false)]
    [InlineData(DocumentationLanguage.CSharp, "13.0", true)]
    [InlineData(DocumentationLanguage.Rust, "1.83.0", true)]
    [InlineData(DocumentationLanguage.JavaScript, "ES2024", true)]
    [InlineData(DocumentationLanguage.JavaScript, "ES2014", false)]
    [InlineData(DocumentationLanguage.JavaScript, "es2024", false)]
    [InlineData(DocumentationLanguage.JavaScript, "2024", false)]
    [InlineData(DocumentationLanguage.JavaScript, "5.1", false)]
    [InlineData(DocumentationLanguage.TypeScript, "5.9", true)]
    [InlineData(DocumentationLanguage.TypeScript, "5.9.3", true)]
    [InlineData(DocumentationLanguage.TypeScript, "ES2024", false)]
    public void A_version_is_only_what_its_language_writes(DocumentationLanguage language, string version, bool valid)
    {
        Assert.Equal(valid, DocumentationVersion.IsValid(language, version));
        if (valid)
        {
            Assert.Equal(version, DocumentationVersion.Require(language, version));
        }
        else
        {
            Assert.Equal(ErrorCode.InvalidVersion,
                Assert.Throws<DomainException>(() => DocumentationVersion.Require(language, version)).Error);
        }
    }

    [Fact]
    public void Versions_compare_as_numbers_and_not_as_text()
    {
        // The reason this exists: "3.9" sorts after "3.10" as text, and before it as a version.
        Assert.True(string.CompareOrdinal("3.9", "3.10") > 0);
        Assert.Equal(-1, DocumentationVersion.Compare(DocumentationLanguage.Python, "3.9", "3.10"));
        Assert.Equal(1, DocumentationVersion.Compare(DocumentationLanguage.Python, "3.13.1", "3.13"));
        Assert.Equal(0, DocumentationVersion.Compare(DocumentationLanguage.Python, "3.13", "3.13.0"));
        Assert.Equal(-1, DocumentationVersion.Compare(DocumentationLanguage.JavaScript, "ES2015", "ES2024"));
    }

    [Fact]
    public void A_range_is_inclusive_and_may_be_open_above()
    {
        Assert.True(DocumentationVersion.InRange(DocumentationLanguage.Python, "3.9", "3.9", "3.13"));
        Assert.True(DocumentationVersion.InRange(DocumentationLanguage.Python, "3.13", "3.9", "3.13"));
        Assert.True(DocumentationVersion.InRange(DocumentationLanguage.Python, "3.99", "3.9", null));
        Assert.False(DocumentationVersion.InRange(DocumentationLanguage.Python, "3.8", "3.9", "3.13"));

        // A ceiling is read at the precision it was written with: 3.13 covers every 3.13 release.
        Assert.True(DocumentationVersion.InRange(DocumentationLanguage.Python, "3.13.2", "3.9", "3.13"));
        Assert.False(DocumentationVersion.InRange(DocumentationLanguage.Python, "3.14", "3.9", "3.13"));
        Assert.True(DocumentationVersion.AtOrBelow(DocumentationLanguage.Python, "3.13.1", "3.13.1"));
        Assert.False(DocumentationVersion.AtOrBelow(DocumentationLanguage.Python, "3.13.2", "3.13.1"));
    }

    [Fact]
    public void A_path_segment_takes_the_components_the_site_writes()
    {
        Assert.Equal("3.13", DocumentationVersion.PathSegment(DocumentationLanguage.Python, "3.13.1", 2));
        Assert.Equal("3", DocumentationVersion.PathSegment(DocumentationLanguage.Python, "3.13.1", 1));
        Assert.Equal("1.83.0", DocumentationVersion.PathSegment(DocumentationLanguage.Rust, "1.83.0", 3));
        Assert.Equal("ES2024", DocumentationVersion.PathSegment(DocumentationLanguage.JavaScript, "ES2024", 1));
        Assert.Throws<DomainException>(() =>
            DocumentationVersion.PathSegment(DocumentationLanguage.Python, "3.13", 3));
        Assert.Throws<DomainException>(() =>
            DocumentationVersion.PathSegment(DocumentationLanguage.Python, "3.13", 0));
    }
}
