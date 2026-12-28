using System.Net;
using CodingAssistant.Application.Atlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;

namespace CodingAssistant.Infrastructure.GitHub;

/// <summary>
/// Downloads one exact public commit archive from the fixed origin <c>codeload.github.com</c> (v1
/// <c>PublicGitHubCommitArchiveDownloader</c>). A caller cannot choose the host, port, path, credentials or a
/// redirect; private repositories are not supported. The archive is bounded and never extracted to disk.
/// </summary>
internal sealed class GitHubArchiveDownloader(HttpMessageHandler? handler = null) : IGitHubArchiveDownloader
{
    public async Task<byte[]> DownloadAsync(GitHubCommit commit, CancellationToken cancellation)
    {
        using var client = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseDefaultCredentials = false,
        }, disposeHandler: handler is null)
        {
            Timeout = TimeSpan.FromSeconds(45),
        };
        var url = new Uri($"https://codeload.github.com/{commit.Owner}/{commit.Repo}/zip/{commit.Commit}", UriKind.Absolute);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("CodingAssistant-CodeAtlas/1.0");
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            {
                throw new DomainException(ErrorCode.AtlasRepositoryNotAccessible);
            }

            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new DomainException(ErrorCode.AtlasRepositoryDownloadFailed);
            }

            if (response.Content.Headers.ContentLength is > AtlasImport.MaxArchiveBytes)
            {
                throw new DomainException(ErrorCode.AtlasArchiveSizeInvalid);
            }

            await using var remote = await response.Content.ReadAsStreamAsync(cancellation);
            using var bytes = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await remote.ReadAsync(buffer, cancellation)) > 0)
            {
                if (bytes.Length + read > AtlasImport.MaxArchiveBytes)
                {
                    throw new DomainException(ErrorCode.AtlasArchiveSizeInvalid);
                }

                await bytes.WriteAsync(buffer.AsMemory(0, read), cancellation);
            }

            return bytes.ToArray();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new DomainException(ErrorCode.AtlasRepositoryDownloadFailed, exception);
        }
    }
}
