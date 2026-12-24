using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Infrastructure.Knowledge;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Infrastructure.Tests;

/// <summary>
/// The fetcher against a handler that stands in for the host. Nothing here opens a socket: the point is
/// which request is made, and which answer is refused.
/// </summary>
public sealed class DocumentationFetcherTests
{
    private const string Page = "https://docs.python.org/3.13/library/csv.html";
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 30, 15, 400, TimeSpan.Zero);
    private static readonly DocumentationProfile Profile =
        DocumentationSourceRegistry.Find("python-library-reference");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static HttpResponseMessage Served(string body, string type = "text/html", string? charset = "utf-8",
        HttpStatusCode status = HttpStatusCode.OK)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.ContentType = new MediaTypeHeaderValue(type) { CharSet = charset };
        return new HttpResponseMessage(status) { Content = content };
    }

    private static Task<IReadOnlyList<DocumentationFetch>> FetchAsync(Handler handler, bool enabled = true,
        string version = "3.13", params string[] urls) =>
        new DocumentationFetcher(enabled, new FixedClock(), handler)
            .FetchAsync(Profile, version, urls.Length == 0 ? [Page] : urls, Token);

    private static async Task<string> RefusedAsync(Handler handler, bool enabled = true, string version = "3.13",
        params string[] urls) =>
        (await Assert.ThrowsAsync<DomainException>(() => FetchAsync(handler, enabled, version, urls))).Error.Code;

    [Fact]
    public async Task Nothing_is_requested_until_the_owner_has_turned_fetching_on()
    {
        var handler = new Handler(_ => Served("<title>T</title><h1>H</h1><p>x</p>"));

        Assert.Equal("DOCUMENTATION_FETCH_DISABLED", await RefusedAsync(handler, enabled: false));
        Assert.Empty(handler.Requested);
    }

    [Fact]
    public async Task One_page_is_read_as_it_was_served()
    {
        var html = DocumentationFixtures.Page(DocumentationFixtures.CsvLibrary);
        var handler = new Handler(_ => Served(html));

        var fetched = Assert.Single(await FetchAsync(handler));

        Assert.Equal(html, fetched.Html);
        Assert.Equal(Page, fetched.CanonicalUrl);

        // The time a snapshot will record: whole seconds, and no fraction of one.
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 9, 30, 15, TimeSpan.Zero), fetched.RetrievedUtc);

        // A GET, and nothing that identifies this computer or its owner.
        var request = Assert.Single(handler.Requested);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(new Uri(Page), request.Url);
        Assert.Equal("CodingAssistant-Documentation/1.0", request.UserAgent);
        Assert.All(new[] { "Authorization", "Cookie", "Referer", "From" },
            header => Assert.DoesNotContain(header, request.Headers, StringComparer.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task An_answer_that_is_not_the_page_is_a_failure_and_is_not_followed(HttpStatusCode status)
    {
        var handler = new Handler(_ =>
        {
            var response = Served("<title>T</title>", status: status);
            response.Headers.Location = new Uri("https://example.com/elsewhere");
            return response;
        });

        Assert.Equal("DOCUMENTATION_FETCH_FAILED", await RefusedAsync(handler));

        // One attempt, and the address it was told to go to instead is never opened.
        var request = Assert.Single(handler.Requested);
        Assert.Equal(new Uri(Page), request.Url);
    }

    [Fact]
    public async Task A_host_that_does_not_answer_fails_once_and_is_not_tried_again()
    {
        var handler = new Handler(_ => throw new HttpRequestException("no route"));

        Assert.Equal("DOCUMENTATION_FETCH_FAILED", await RefusedAsync(handler));
        Assert.Single(handler.Requested);
    }

    [Fact]
    public async Task Only_the_kind_of_content_the_profile_declares_is_accepted()
    {
        const string body = "<title>T</title><h1>H</h1><p>x</p>";
        Assert.Equal("DOCUMENTATION_CONTENT_REJECTED",
            await RefusedAsync(new Handler(_ => Served(body, type: "application/json"))));
        Assert.Equal("DOCUMENTATION_CONTENT_REJECTED",
            await RefusedAsync(new Handler(_ => Served(body, type: "text/plain"))));
        Assert.Equal("DOCUMENTATION_CONTENT_REJECTED",
            await RefusedAsync(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, new MediaTypeHeaderValue("text/html")) { Headers = { ContentType = null } },
            })));

        // An encoding this reader cannot take at its word is refused rather than guessed at.
        Assert.Equal("DOCUMENTATION_CONTENT_REJECTED",
            await RefusedAsync(new Handler(_ => Served(body, charset: "windows-1252"))));
        Assert.Single(await FetchAsync(new Handler(_ => Served(body, charset: null))));
        Assert.Single(await FetchAsync(new Handler(_ => Served(body, charset: "US-ASCII"))));
    }

    [Fact]
    public async Task A_page_larger_than_the_profile_allows_is_refused_whether_or_not_it_says_so()
    {
        var oversized = new string('x', Profile.MaximumFetchBytes + 1);
        Assert.Equal("DOCUMENTATION_CONTENT_REJECTED", await RefusedAsync(new Handler(_ => Served(oversized))));

        // The same, with no length declared: the read itself stops at the limit.
        Assert.Equal("DOCUMENTATION_CONTENT_REJECTED", await RefusedAsync(new Handler(_ =>
        {
            var content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(oversized)));
            content.Headers.ContentType = new MediaTypeHeaderValue("text/html") { CharSet = "utf-8" };
            content.Headers.ContentLength = null;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        })));
    }

    [Fact]
    public async Task A_body_that_is_not_text_at_all_is_refused()
    {
        var handler = new Handler(_ =>
        {
            var content = new ByteArrayContent([0xC3, 0x28, 0xA0, 0xA1]);
            content.Headers.ContentType = new MediaTypeHeaderValue("text/html") { CharSet = "utf-8" };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        Assert.Equal("DOCUMENTATION_CONTENT_REJECTED", await RefusedAsync(handler));
        Assert.Equal("DOCUMENTATION_CONTENT_REJECTED", await RefusedAsync(new Handler(_ => Served(""))));
    }

    [Fact]
    public async Task An_address_the_profile_does_not_cover_never_reaches_a_request()
    {
        var handler = new Handler(_ => Served("<title>T</title><h1>H</h1><p>x</p>"));
        foreach (var url in new[]
        {
            "https://example.com/3.13/library/csv.html",
            "http://docs.python.org/3.13/library/csv.html",
            "https://docs.python.org/3.13/tutorial/csv.html",
            "https://docs.python.org/3.13/library/csv.html?v=1",
            "https://docs.python.org:8443/3.13/library/csv.html",
            "https://user@docs.python.org/3.13/library/csv.html",
            "https://docs.python.org/3.12/library/csv.html",
        })
        {
            await Assert.ThrowsAsync<DomainException>(() => FetchAsync(handler, urls: [url]));
        }

        // A version this profile does not serve is refused as well, before anything is opened.
        await Assert.ThrowsAsync<DomainException>(() => FetchAsync(handler, version: "3.8",
            urls: ["https://docs.python.org/3.8/library/csv.html"]));
        Assert.Empty(handler.Requested);
    }

    [Fact]
    public async Task One_act_reads_the_pages_it_was_given_and_no_more()
    {
        var handler = new Handler(_ => Served("<title>T</title><h1>H</h1><p>x</p>"));
        var many = Enumerable.Range(0, Profile.MaximumPagesPerFetch + 1)
            .Select(index => $"https://docs.python.org/3.13/library/page{index}.html").ToArray();

        Assert.Equal("INVALID_INPUT", await RefusedAsync(handler, urls: many));
        Assert.Equal("INVALID_INPUT", await RefusedAsync(handler, urls: [Page, Page]));
        Assert.Empty(handler.Requested);

        var fetched = await FetchAsync(handler, urls: [.. many.Take(Profile.MaximumPagesPerFetch)]);
        Assert.Equal(Profile.MaximumPagesPerFetch, fetched.Count);
        Assert.Equal([.. many.Take(Profile.MaximumPagesPerFetch)], [.. fetched.Select(page => page.CanonicalUrl)]);
    }

    [Fact]
    public async Task A_page_that_fails_stops_the_act_where_it_stands()
    {
        var handler = new Handler(request => request.RequestUri!.AbsolutePath.EndsWith("b.html", StringComparison.Ordinal)
            ? Served("<title>T</title>", status: HttpStatusCode.InternalServerError)
            : Served("<title>T</title><h1>H</h1><p>x</p>"));

        Assert.Equal("DOCUMENTATION_FETCH_FAILED", await RefusedAsync(handler, urls:
        [
            "https://docs.python.org/3.13/library/a.html",
            "https://docs.python.org/3.13/library/b.html",
            "https://docs.python.org/3.13/library/c.html",
        ]));

        // The third page is never asked for.
        Assert.Equal(2, handler.Requested.Count);
    }

    [Fact]
    public void The_request_the_fetcher_makes_itself_carries_nothing_of_this_computer()
    {
        using var handler = DocumentationFetcher.Handler();

        // A redirect is not followed, no cookie is kept or sent, no credential of this computer is
        // offered, and no proxy stands between the request and the host.
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.False(handler.UseDefaultCredentials);
        Assert.False(handler.UseProxy);
        Assert.Null(handler.Credentials);
        Assert.Null(handler.Proxy);
        Assert.Null(handler.DefaultProxyCredentials);
        Assert.False(handler.PreAuthenticate);
        Assert.Empty(handler.ClientCertificates);

        // The certificate of a documentation host is checked as the platform checks any other: nothing
        // here accepts one the platform would not, and nothing here pins an older protocol.
        Assert.Null(handler.ServerCertificateCustomValidationCallback);
        Assert.Equal(SslProtocols.None, handler.SslProtocols);
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record Seen(HttpMethod Method, Uri? Url, string? UserAgent, IReadOnlyList<string> Headers);

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private readonly List<Seen> _requested = [];

        public IReadOnlyList<Seen> Requested => _requested;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            _requested.Add(new Seen(request.Method, request.RequestUri, request.Headers.UserAgent.ToString(),
                [.. request.Headers.Select(header => header.Key)]));
            return Task.FromResult(respond(request));
        }
    }
}
