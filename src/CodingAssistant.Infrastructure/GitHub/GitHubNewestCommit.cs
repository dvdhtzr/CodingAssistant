using System.Net;
using System.Text;
using CodingAssistant.Application.Atlas;
using CodingAssistant.Domain;

namespace CodingAssistant.Infrastructure.GitHub;

/// <summary>
/// Asks the fixed origin <c>api.github.com</c> for the newest commit on a public repository's default branch. No
/// credentials, cookies or redirects are used, and only a full commit hash is accepted as an answer.
/// </summary>
internal sealed class GitHubNewestCommit(HttpMessageHandler? handler = null) : IGitHubNewestCommit
{
    private const int HashLength = 40;

    public async Task<string> FindAsync(string owner, string repo, CancellationToken cancellation)
    {
        using var client = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseDefaultCredentials = false,
        }, disposeHandler: handler is null)
        {
            Timeout = TimeSpan.FromSeconds(20),
        };
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri($"https://api.github.com/repos/{owner}/{repo}/commits/HEAD", UriKind.Absolute));
        request.Headers.UserAgent.ParseAdd("CodingAssistant-CodeAtlas/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github.sha"); // The answer is the hash alone.
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new DomainException(ErrorCode.AtlasRepositoryNotAccessible);
            }

            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw Unknown(); // Also GitHub's hourly limit for requests without an account, and a moved repository.
            }

            await using var remote = await response.Content.ReadAsStreamAsync(cancellation);
            var bytes = new byte[HashLength + 1];
            var read = await remote.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellation);
            var hash = Encoding.ASCII.GetString(bytes, 0, read);
            return read == HashLength && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ? hash : throw Unknown();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException)
        {
            cancellation.ThrowIfCancellationRequested();
            throw Unknown(exception);
        }
    }

    private static DomainException Unknown(Exception? cause = null) => cause is null
        ? new(ErrorCode.AtlasNewestCommitUnknown) : new(ErrorCode.AtlasNewestCommitUnknown, cause);
}
