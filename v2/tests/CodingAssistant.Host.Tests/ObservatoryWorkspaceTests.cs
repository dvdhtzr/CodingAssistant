using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain.Agents;
using Microsoft.Extensions.DependencyInjection;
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

    [Fact]
    public async Task Existing_inference_gate_writes_durable_project_scoped_lifecycle_evidence()
    {
        var project = await host.SeedProjectAsync("Observatory fixture");
        var other = await host.SeedProjectAsync("Other fixture");
        var gate = host.Services.GetRequiredService<InferenceGate>();
        var client = host.CreateAuthenticatedClient();
        var path = $"/api/projects/{project.Id}/activity";
        await using var session = await gate.BeginAsync(new InferenceRequest(
            project.Id, AgentRole.SoftwareEngineer, "fixture-observation", null, "small:3b"), Token);

        var started = await client.GetFromJsonAsync<JsonElement>(path, Token);
        var start = started.GetProperty("events").EnumerateArray().Single(e =>
            e.GetProperty("kind").GetString() == "OllamaRequestStarted");
        Assert.Equal(session.Lease.Id, start.GetProperty("referenceId").GetString());

        await session.CompleteAsync();
        var after = started.GetProperty("nextAfter").GetInt64();
        var page = await client.GetFromJsonAsync<JsonElement>($"{path}?after={after}", Token);
        var terminal = page.GetProperty("events").EnumerateArray().Single(e =>
            e.GetProperty("kind").GetString() == "OllamaResponseAccepted");
        Assert.Equal(session.Lease.Id, terminal.GetProperty("referenceId").GetString());
        Assert.True(terminal.GetProperty("sequence").GetInt64() > after);
        var unrelated = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{other.Id}/activity", Token);
        Assert.DoesNotContain(unrelated.GetProperty("events").EnumerateArray(),
            e => e.GetProperty("referenceId").GetString() == session.Lease.Id);
    }
}
