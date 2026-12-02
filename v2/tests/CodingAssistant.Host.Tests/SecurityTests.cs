using System.Net;
using CodingAssistant.Domain;
using CodingAssistant.Host.Configuration;
using CodingAssistant.Host.Errors;
using CodingAssistant.Host.Security;

namespace CodingAssistant.Host.Tests;

public sealed class AuthenticationTests(TestHost host) : IClassFixture<TestHost>
{
    [Fact]
    public async Task Health_endpoint_is_public_and_sends_security_headers()
    {
        var response = await host.CreateClient().GetAsync("/healthz", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task Api_rejects_missing_bearer()
    {
        var response = await host.CreateClient().GetAsync("/api/status", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff")]
    [InlineData("not-a-token")]
    [InlineData("")]
    public async Task Api_rejects_wrong_bearer(string token)
    {
        var response = await host.CreateAuthenticatedClient(token)
            .GetAsync("/api/status", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Api_accepts_owner_token()
    {
        var response = await host.CreateAuthenticatedClient()
            .GetAsync("/api/status", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Api_accepts_a_browser_session_issued_for_this_owner()
    {
        var session = new BrowserSessions(Convert.FromHexString(TestHost.OwnerToken), TimeProvider.System).Issue();

        var response = await host.CreateAuthenticatedClient(session)
            .GetAsync("/api/status", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Session_bootstrap_is_unavailable_off_Windows_and_refused_without_browser_headers()
    {
        var response = await host.CreateClient()
            .PostAsync("/api/local-session", null, TestContext.Current.CancellationToken);

        var expected = OperatingSystem.IsWindows() ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound;
        Assert.Equal(expected, response.StatusCode);
    }
}

public sealed class BrowserSessionTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly byte[] Key = Convert.FromHexString(TestHost.OwnerToken);

    [Fact]
    public void Session_expires_after_its_lifetime()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        var sessions = new BrowserSessions(Key, clock);
        var token = sessions.Issue();

        clock.Now += BrowserSessions.Lifetime - TimeSpan.FromSeconds(1);
        Assert.True(sessions.IsValid(token));

        clock.Now += TimeSpan.FromSeconds(2);
        Assert.False(sessions.IsValid(token));
    }

    [Fact]
    public void Session_from_another_owner_key_is_rejected()
    {
        var token = new BrowserSessions(new byte[32], TimeProvider.System).Issue();

        Assert.False(new BrowserSessions(Key, TimeProvider.System).IsValid(token));
    }

    [Fact]
    public void Tampered_session_is_rejected()
    {
        var sessions = new BrowserSessions(Key, TimeProvider.System);
        var token = sessions.Issue();
        var tampered = token[..^1] + (token[^1] == '0' ? '1' : '0');

        Assert.False(sessions.IsValid(tampered));
    }
}

public sealed class ConfigurationAndErrorTests
{
    [Fact]
    public void Every_error_category_has_an_http_status()
    {
        Assert.All(Enum.GetValues<ErrorCategory>(), category => Assert.InRange(ErrorResults.StatusFor(category), 400, 599));
    }

    [Theory]
    [InlineData("", 5099)]
    [InlineData(TestHost.OwnerToken, 80)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF", 5099)]
    public void Invalid_settings_are_reported(string token, int port)
    {
        var options = new CodingAssistantOptions { OwnerToken = token, Port = port };

        Assert.NotEmpty(options.Validate());
    }

    [Fact]
    public void Control_plane_binds_only_to_ipv4_loopback()
    {
        var options = new CodingAssistantOptions { OwnerToken = TestHost.OwnerToken };

        Assert.Empty(options.Validate());
        Assert.Equal("http://127.0.0.1:5099", options.BindUrl);
    }
}
