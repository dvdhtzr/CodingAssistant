using System.Net;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Infrastructure.GitHub;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class GitHubArchiveDownloaderTests
{
    private static readonly GitHubCommit Commit = new("example", "Project", new string('a', 40));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_the_fixed_codeload_url_for_the_exact_commit_is_requested()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });

        var bytes = await new GitHubArchiveDownloader(handler).DownloadAsync(Commit, Token);

        Assert.Equal([1, 2, 3], bytes);
        Assert.Equal(new Uri("https://codeload.github.com/example/Project/zip/" + new string('a', 40)), handler.Requested);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "ATLAS_REPOSITORY_NOT_ACCESSIBLE")]
    [InlineData(HttpStatusCode.Forbidden, "ATLAS_REPOSITORY_NOT_ACCESSIBLE")]
    [InlineData(HttpStatusCode.Found, "ATLAS_REPOSITORY_DOWNLOAD_FAILED")]
    [InlineData(HttpStatusCode.InternalServerError, "ATLAS_REPOSITORY_DOWNLOAD_FAILED")]
    public async Task Failures_and_redirects_are_reported_without_following(HttpStatusCode status, string code)
    {
        var handler = new Handler(_ => new HttpResponseMessage(status));

        var error = await Assert.ThrowsAsync<DomainException>(() => new GitHubArchiveDownloader(handler).DownloadAsync(Commit, Token));

        Assert.Equal(code, error.Error.Code);
    }

    [Fact]
    public async Task Oversized_archives_are_stopped_while_reading()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new MemoryStream(new byte[AtlasImport.MaxArchiveBytes + 1])),
        });

        var error = await Assert.ThrowsAsync<DomainException>(() => new GitHubArchiveDownloader(handler).DownloadAsync(Commit, Token));

        Assert.Equal(ErrorCode.AtlasArchiveSizeInvalid, error.Error);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public Uri? Requested { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested = request.RequestUri;
            return Task.FromResult(respond(request));
        }
    }
}
