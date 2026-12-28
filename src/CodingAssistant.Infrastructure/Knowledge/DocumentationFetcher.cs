using System.Net;
using System.Text;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;

namespace CodingAssistant.Infrastructure.Knowledge;

/// <summary>
/// Reads documentation pages from the one host a profile pins. The caller cannot choose the host, the
/// port, a path outside the profile, a credential or a redirect, and there is no fallback host and no
/// cached substitute: a page that cannot be read under these rules is reported as a failure.
///
/// It is off unless the owner has enabled it, it is driven by the owner's act alone, and it reads. It
/// never writes, never follows a link out of a page, and never runs anything it was given. See
/// docs/SECURITY.md, "Documentation opened from the web".
/// </summary>
internal sealed class DocumentationFetcher(bool enabled, TimeProvider clock, HttpMessageHandler? handler = null)
    : IDocumentationFetcher
{
    /// <summary>One attempt, and this long for it, so a failure reaches the owner instead of a second request.</summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    /// <summary>The only encodings a documentation page may declare. UTF-8 is what the pinned hosts serve.</summary>
    private static readonly string[] Charsets = ["utf-8", "us-ascii"];

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// How the one request is made when no handler is given, which is every case but a test. A redirect is
    /// not followed, no cookie is kept or sent, no credential of this computer is offered, and no proxy
    /// stands between the request and the host. Named so that a test can read these four and fail if they
    /// change: the fetcher cannot be pointed at a loopback server, because a profile's host must be a DNS
    /// name and the address is always that host on the default port.
    /// </summary>
    internal static HttpClientHandler Handler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseDefaultCredentials = false,
        UseProxy = false,
    };

    public async Task<IReadOnlyList<DocumentationFetch>> FetchAsync(DocumentationProfile profile, string version,
        IReadOnlyList<string> urls, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(profile);

        // Nothing contacts a documentation host until the owner has turned this on.
        if (!enabled)
        {
            throw new DomainException(ErrorCode.DocumentationFetchDisabled);
        }

        profile.Require();
        profile.RequireServed(version);
        if (urls is null || urls.Count == 0 || urls.Count > profile.MaximumPagesPerFetch)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        // Every address is made canonical for this profile and version before anything is opened, so a
        // host, a port, a query or a path the profile does not declare never reaches a request.
        var addresses = urls.Select(url => DocumentationPath.Canonical(profile, version, url)).ToArray();
        if (addresses.Distinct(StringComparer.Ordinal).Count() != addresses.Length)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        using var client = new HttpClient(handler ?? Handler(), disposeHandler: handler is null)
        {
            Timeout = Deadline,
            MaxResponseContentBufferSize = profile.MaximumFetchBytes,
        };

        var pages = new List<DocumentationFetch>(addresses.Length);
        foreach (var address in addresses)
        {
            pages.Add(await ReadAsync(client, profile, address, cancellation));
        }

        return pages;
    }

    private async Task<DocumentationFetch> ReadAsync(HttpClient client, DocumentationProfile profile, string address,
        CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address, UriKind.Absolute));
        // A generic client name, and nothing about this computer, its owner or its projects.
        request.Headers.UserAgent.ParseAdd("CodingAssistant-Documentation/1.0");
        request.Headers.Accept.ParseAdd(profile.ContentType);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);

            // Exactly one answer is accepted. A redirect is an answer from the wrong address, so it fails
            // here instead of being followed.
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new DomainException(ErrorCode.DocumentationFetchFailed);
            }

            RequireContent(profile, response);
            return new DocumentationFetch(address, await TextAsync(profile, response, cancellation), Now());
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            cancellation.ThrowIfCancellationRequested();

            // One attempt. The owner is told, and may act again.
            throw new DomainException(ErrorCode.DocumentationFetchFailed, exception);
        }
    }

    private static void RequireContent(DocumentationProfile profile, HttpResponseMessage response)
    {
        var type = response.Content.Headers.ContentType;
        if (!string.Equals(type?.MediaType, profile.ContentType, StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException(ErrorCode.DocumentationContentRejected);
        }

        if (type!.CharSet is { Length: > 0 } charset
            && !Charsets.Contains(charset.Trim('"').ToLowerInvariant(), StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.DocumentationContentRejected);
        }

        if (response.Content.Headers.ContentLength is { } length && length > profile.MaximumFetchBytes)
        {
            throw new DomainException(ErrorCode.DocumentationContentRejected);
        }
    }

    /// <summary>Reads at most the profile's limit, and decodes it strictly: a page is text or it is nothing.</summary>
    private static async Task<string> TextAsync(DocumentationProfile profile, HttpResponseMessage response,
        CancellationToken cancellation)
    {
        await using var remote = await response.Content.ReadAsStreamAsync(cancellation);
        using var bytes = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await remote.ReadAsync(buffer, cancellation)) > 0)
        {
            if (bytes.Length + read > profile.MaximumFetchBytes)
            {
                throw new DomainException(ErrorCode.DocumentationContentRejected);
            }

            await bytes.WriteAsync(buffer.AsMemory(0, read), cancellation);
        }

        if (bytes.Length == 0)
        {
            throw new DomainException(ErrorCode.DocumentationContentRejected);
        }

        try
        {
            return Utf8.GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException exception)
        {
            throw new DomainException(ErrorCode.DocumentationContentRejected, exception);
        }
    }

    /// <summary>Whole seconds, because that is what a snapshot records.</summary>
    private DateTimeOffset Now()
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        return new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, TimeSpan.Zero);
    }
}
