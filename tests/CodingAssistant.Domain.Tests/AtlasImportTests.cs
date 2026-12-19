using CodingAssistant.Domain.Atlas;

namespace CodingAssistant.Domain.Tests;

/// <summary>v1 Code Atlas smoke checks for GitHub import requests (lines 2084-2119), ported with the same inputs.</summary>
public sealed class GitHubCommitTests
{
    private static readonly string CommitHash = new('a', 40);

    [Fact]
    public void Exact_public_github_repository_and_sha_are_parsed()
    {
        var parsed = GitHubCommit.Parse("https://github.com/example/Project.git", CommitHash);

        Assert.Equal(("example", "Project", CommitHash), (parsed.Owner, parsed.Repo, parsed.Commit));
        Assert.Equal("https://github.com/example/Project", parsed.RepositoryUrl);
    }

    [Theory]
    [InlineData("https://example.com/owner/Project")]
    [InlineData("http://github.com/owner/Project")]
    [InlineData("https://github.com@evil.example/owner/Project")]
    [InlineData("https://github.com/owner/Project?redirect=evil")]
    [InlineData("https://github.com/owner/Project/tree/main")]
    [InlineData("https://github.com/owner/../Project")]
    [InlineData("https://github.com/owner/Project#fragment")]
    [InlineData("https://github.com:8443/owner/Project")]
    [InlineData("https://github.com/.hidden/Project")]
    public void Noncanonical_user_supplied_github_url_is_rejected(string url) =>
        Assert.Equal(ErrorCode.AtlasImportInputInvalid,
            Assert.Throws<DomainException>(() => GitHubCommit.Parse(url, CommitHash)).Error);

    [Theory]
    [InlineData("main")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData(null)]
    public void Unpinned_branch_or_malformed_commit_is_never_accepted(string? commit) =>
        Assert.Equal(ErrorCode.AtlasImportInputInvalid,
            Assert.Throws<DomainException>(() => GitHubCommit.Parse("https://github.com/example/Project", commit)).Error);
}
