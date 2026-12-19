using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace CodingAssistant.Host.Tests;

/// <summary>The registry and status are descriptions, not authorization to execute.</summary>
public sealed class ExecutionBoundaryTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Owner_authentication_does_not_enable_any_runtime_profile()
    {
        using var client = host.CreateAuthenticatedClient();
        var status = await client.GetFromJsonAsync<JsonElement>("/api/status", Token);
        var registry = await client.GetFromJsonAsync<JsonElement>("/api/runtime-profiles", Token);

        Assert.False(status.GetProperty("executionEnabled").GetBoolean());
        Assert.True(status.GetProperty("localOnly").GetBoolean());
        Assert.False(registry.GetProperty("registryExecutionAvailable").GetBoolean());
        var profiles = registry.GetProperty("profiles").EnumerateArray().ToArray();
        Assert.NotEmpty(profiles);
        Assert.Contains(profiles, p => p.GetProperty("id").GetString() == "static-web");
        Assert.Contains(profiles, p => p.GetProperty("id").GetString() == "legacy-dotnet-pilot");
        Assert.Contains(profiles, p => p.GetProperty("id").GetString() == "node-server");
        foreach (var profile in profiles)
        {
            Assert.False(profile.GetProperty("executableViaRegistry").GetBoolean());
            var id = profile.GetProperty("id").GetString();
            var detail = await client.GetFromJsonAsync<JsonElement>("/api/runtime-profiles/" + id, Token);
            Assert.False(detail.GetProperty("executableViaRegistry").GetBoolean());
        }

        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/api/runtime-profiles/owner-supplied", Token)).StatusCode);
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/runtime-profiles", Token)).StatusCode);
    }
}
