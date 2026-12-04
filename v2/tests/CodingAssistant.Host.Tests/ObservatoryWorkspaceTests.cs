using System.Net;
using Microsoft.AspNetCore.Hosting;

namespace CodingAssistant.Host.Tests;

public sealed class ObservatoryWorkspaceTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/")]
    [InlineData("/observatory")]
    [InlineData("/observatory/assets/index-fake.js")]
    public async Task Workspace_is_not_served_by_default(string path)
    {
        var response = await host.CreateClient().GetAsync(path, Token);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Enabled_workspace_exposes_only_a_safe_launch_link_and_preserves_api_authentication()
    {
        using var enabled = host.WithWebHostBuilder(builder =>
            builder.UseSetting("CodingAssistant:ObservatoryEnabled", "true"));
        using var client = enabled.CreateClient();
        var launch = await client.GetAsync("/", Token);
        Assert.Equal(HttpStatusCode.OK, launch.StatusCode);
        Assert.Contains("href=\"/observatory\"", await launch.Content.ReadAsStringAsync(Token));
        Assert.Contains("default-src 'none'", launch.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/projects", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/observatory/assets/owner-token.dpapi", Token)).StatusCode);
    }
}
