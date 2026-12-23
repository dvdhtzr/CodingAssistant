using System.Net;
using CodingAssistant.Domain;
using CodingAssistant.Infrastructure.GitHub;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class GitHubNewestCommitTests
{
    private static readonly string Hash = new('a', 40);

    private sealed class Reply(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task The_fixed_origin_is_asked_without_credentials()
    {
        using var reply = new Reply(HttpStatusCode.OK, Hash);

        Assert.Equal(Hash, await new GitHubNewestCommit(reply).FindAsync("example", "Project", TestContext.Current.CancellationToken));
        Assert.Equal("https://api.github.com/repos/example/Project/commits/HEAD", reply.Asked!.RequestUri!.AbsoluteUri);
        Assert.Null(reply.Asked.Headers.Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "", "ATLAS_REPOSITORY_NOT_ACCESSIBLE")]
    [InlineData(HttpStatusCode.Forbidden, "", "ATLAS_NEWEST_COMMIT_UNKNOWN")]
    [InlineData(HttpStatusCode.MovedPermanently, "", "ATLAS_NEWEST_COMMIT_UNKNOWN")]
    [InlineData(HttpStatusCode.OK, "main", "ATLAS_NEWEST_COMMIT_UNKNOWN")]
    [InlineData(HttpStatusCode.OK, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaab", "ATLAS_NEWEST_COMMIT_UNKNOWN")]
    public async Task Anything_but_one_full_hash_is_refused(HttpStatusCode status, string body, string code)
    {
        using var reply = new Reply(status, body);

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            new GitHubNewestCommit(reply).FindAsync("example", "Project", TestContext.Current.CancellationToken));

        Assert.Equal(code, error.Error.Code);
    }
}
