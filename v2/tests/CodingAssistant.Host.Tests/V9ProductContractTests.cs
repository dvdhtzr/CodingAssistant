using System.Net;
using System.Text.Json;

namespace CodingAssistant.Host.Tests;

/// <summary>Generate the real authenticated OpenAPI documents from isolated, model-free TestHosts.
/// Only the optional explicit evidence directory receives schema artifacts; no application requests
/// other than read-only status, features and OpenAPI are made.</summary>
public sealed class V9ProductContractTests
{
    private const string OpenApiPath = "/api/openapi/v1.json";
    private const string KnowledgePath = "/api/projects/{projectId}/knowledge/sources";
    private const string McpPath = "/api/projects/{projectId}/mcp-fixture/grants";
    private const string ObservatoryPath = "/api/projects/{projectId}/observatory/invocations";
    private const string CoveragePath = "/api/projects/{projectId}/observatory/lineage-rechecks/{jobId}/{leaseId}";

    [Fact]
    public async Task Generates_authenticated_core_and_opt_in_contracts_without_admission()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var core = new TestHost();
        await using var optional = new TestHost
        {
            KnowledgeEnabled = true,
            McpFixturePort = 5197,
            ObservatoryEnabled = true,
            RoleObservationEnabled = true,
        };

        await CheckHostAsync(core, false, "core.openapi.json", cancellation);
        await CheckHostAsync(optional, true, "optional.openapi.json", cancellation);
    }

    private static async Task CheckHostAsync(TestHost host, bool enabled, string fileName, CancellationToken cancellation)
    {
        using var unauthenticated = host.CreateClient();
        using var client = host.CreateAuthenticatedClient();
        using var denied = await unauthenticated.GetAsync(OpenApiPath, cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var featureDenied = await unauthenticated.GetAsync("/api/features", cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, featureDenied.StatusCode);
        using var featureResponse = await client.GetAsync("/api/features", cancellation);
        featureResponse.EnsureSuccessStatusCode();
        using var features = JsonDocument.Parse(await featureResponse.Content.ReadAsStringAsync(cancellation));
        foreach (var name in new[] { "knowledgeEnabled", "mcpFixtureEnabled", "observatoryEnabled", "observatoryRoleCoverageEnabled" })
        {
            Assert.Equal(enabled, features.RootElement.GetProperty(name).GetBoolean());
        }

        Assert.False(features.RootElement.GetProperty("observatoryProtectedCaptureEnabled").GetBoolean());
        using var statusResponse = await client.GetAsync("/api/status", cancellation);
        statusResponse.EnsureSuccessStatusCode();
        using var status = JsonDocument.Parse(await statusResponse.Content.ReadAsStringAsync(cancellation));
        Assert.True(status.RootElement.GetProperty("localOnly").GetBoolean());
        Assert.False(status.RootElement.GetProperty("executionEnabled").GetBoolean());

        using var response = await client.GetAsync(OpenApiPath, cancellation);
        response.EnsureSuccessStatusCode();
        var raw = await response.Content.ReadAsStringAsync(cancellation);
        Assert.DoesNotContain(TestHost.OwnerToken, raw, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(raw);
        var paths = document.RootElement.GetProperty("paths");
        foreach (var path in new[] { KnowledgePath, McpPath, ObservatoryPath, CoveragePath })
        {
            Assert.Equal(enabled, paths.TryGetProperty(path, out _));
        }

        foreach (var (path, method, id, code) in new[]
        {
            ("/api/status", "get", "V9Status", "200"),
            ("/api/features", "get", "V9Features", "200"),
            ("/api/local-session", "post", "V9LocalSession", "200"),
            ("/api/projects", "get", "V9ListProjects", "200"),
            ("/api/projects", "post", "V9CreateProject", "201"),
            ("/api/projects/{projectId}", "get", "V9GetProject", "200"),
            ("/api/projects/{projectId}", "delete", "V9DeleteProject", "204"),
            ("/api/projects/{projectId}/activity", "get", "V9ProjectActivity", "200"),
        })
        {
            var operation = paths.GetProperty(path).GetProperty(method);
            Assert.Equal(id, operation.GetProperty("operationId").GetString());
            var result = operation.GetProperty("responses").GetProperty(code);
            if (code != "204")
            {
                Assert.True(result.GetProperty("content").GetProperty("application/json").TryGetProperty("schema", out _));
            }

            if (id == "V9CreateProject")
            {
                Assert.True(operation.GetProperty("requestBody").GetProperty("content")
                    .GetProperty("application/json").TryGetProperty("schema", out _));
            }
        }

        var output = Environment.GetEnvironmentVariable("CA_V9_SCHEMA_OUTPUT");
        if (!string.IsNullOrEmpty(output))
        {
            // The owner runner creates this unique directory and requires it to be outside the repository.
            await using var stream = new FileStream(Path.Combine(output, fileName), FileMode.CreateNew, FileAccess.Write);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(raw.AsMemory(), cancellation);
        }
    }
}
