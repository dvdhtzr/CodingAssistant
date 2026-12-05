using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Domain.Primitives;
using Microsoft.AspNetCore.Hosting;

namespace CodingAssistant.Host.Tests;

public sealed class ObservatoryRecordingTests(TestHost host) : IClassFixture<TestHost>
{
    [Fact]
    public async Task Recording_readback_is_authenticated_and_cannot_activate_capture()
    {
        var token = TestContext.Current.CancellationToken;
        var project = await host.SeedProjectAsync();
        var path = $"/api/projects/{project.Id}/observatory/recording";
        using var disabled = host.CreateAuthenticatedClient();
        Assert.Equal(HttpStatusCode.NotFound, (await disabled.GetAsync(path, token)).StatusCode);
        using var enabled = host.WithWebHostBuilder(builder =>
            builder.UseSetting("CodingAssistant:ObservatoryEnabled", "true"));
        using var anonymous = enabled.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path, token)).StatusCode);
        using var client = enabled.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestHost.OwnerToken);
        using var response = await client.GetAsync(path, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var status = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        Assert.Equal(project.Id.Value, status.GetProperty("projectId").GetString());
        Assert.Equal("Operational", status.GetProperty("level").GetString());
        Assert.Equal(0, status.GetProperty("revision").GetInt64());
        Assert.False(status.GetProperty("protectedCaptureQualified").GetBoolean());
        Assert.False(status.GetProperty("protectedCaptureAvailable").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(
            $"/api/projects/{HexId.New()}/observatory/recording", token)).StatusCode);
        using var attempted = await client.PutAsJsonAsync(path, new
        {
            level = "FullProtocol",
            expectedRevision = 0,
            confirmation = $"RECORD {project.Id} 0 FullProtocol",
        }, token);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, attempted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(
            $"/api/projects/{project.Id}/observatory/captures/{HexId.New()}", token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(
            $"/api/projects/{project.Id}/observatory/invocations/{HexId.New()}/captures?revision=1", token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(path + "/purge", new
        {
            expectedRevision = 0,
            confirmation = $"PURGE {project.Id} 0",
        }, token)).StatusCode);
        var invocationPath = $"/api/projects/{project.Id}/observatory/invocations/{HexId.New()}";
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(invocationPath + "/inventory?revision=1", token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(invocationPath + "/exports", new
        {
            revision = 1,
            mode = "Metadata",
            captureId = (string?)null,
            confirmation = "not authorized",
        }, token)).StatusCode);
        Assert.False(File.Exists(Path.Combine(host.DataDirectory, "observatory-capture-key.dpapi")));
    }
}
