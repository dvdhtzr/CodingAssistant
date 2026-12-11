using System.Net;
using System.Text.Json;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Capabilities;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Capabilities;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

/// <summary>Real loopback HTTP protocol fixture; no Ollama or generated execution.</summary>
public sealed class McpLoopbackFixtureTests
{
    [Fact]
    public async Task Actual_initialize_list_and_call_against_owned_ephemeral_loopback_fixture()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var fixture = builder.Build();
        var methods = new List<string>();
        fixture.MapPost("/mcp", async (HttpContext context) =>
        {
            using var document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var root = document.RootElement;
            var method = root.GetProperty("method").GetString()!;
            methods.Add(method);
            if (method != "initialize" &&
                context.Request.Headers["MCP-Protocol-Version"].ToString() != McpFixtureProtocol.ProtocolVersion)
            {
                context.Response.StatusCode = 400;
                return;
            }

            switch (method)
            {
                case "initialize":
                    await context.Response.WriteAsJsonAsync(new
                    {
                        jsonrpc = "2.0",
                        id = 1,
                        result = new
                        {
                            protocolVersion = McpFixtureProtocol.ProtocolVersion,
                            serverInfo = new { name = McpFixtureProtocol.ServerName, version = McpFixtureProtocol.ServerVersion },
                            capabilities = new { tools = new { } },
                        },
                    }, context.RequestAborted);
                    break;
                case "notifications/initialized":
                    context.Response.StatusCode = 202;
                    break;
                case "tools/list":
                    await context.Response.WriteAsJsonAsync(new
                    {
                        jsonrpc = "2.0",
                        id = 2,
                        result = new
                        {
                            tools = new[]
                            {
                                new
                                {
                                    name = McpFixtureProtocol.ToolName,
                                    description = McpFixtureProtocol.Description,
                                    inputSchema = McpFixtureProtocol.InputSchema(),
                                    annotations = new { readOnlyHint = true, destructiveHint = false, openWorldHint = false },
                                },
                            },
                        },
                    }, context.RequestAborted);
                    break;
                case "tools/call":
                    var parameters = root.GetProperty("params");
                    var fact = parameters.GetProperty("arguments").GetProperty("factId").GetString();
                    if (parameters.GetProperty("name").GetString() != McpFixtureProtocol.ToolName ||
                        fact is not ("storage" or "journal"))
                    {
                        context.Response.StatusCode = 400;
                        return;
                    }

                    await context.Response.WriteAsJsonAsync(new
                    {
                        jsonrpc = "2.0",
                        id = 3,
                        result = new { content = new[] { new { type = "text", text = fact == "journal" ? "WAL" : "SQLite" } }, isError = false },
                    }, context.RequestAborted);
                    break;
                default:
                    context.Response.StatusCode = 400;
                    break;
            }
        });

        await fixture.StartAsync(cancellation);
        try
        {
            var endpoint = new Uri(fixture.Urls.Single());
            Assert.Equal("127.0.0.1", endpoint.Host);
            var grant = new McpFixtureGrant(ProjectId.New(), HexId.New(), AgentRole.SoftwareEngineer,
                McpFixtureGrant.QualificationPurpose, endpoint.Port, "qwen3.5:9b", Sha256Hex.Of("fixture-model").Value);
            // This is a disposable transport control, not owner grant or actual model admission.
            var result = await new McpFixtureClient().CallAsync(grant, grant.Confirmation(), "journal",
                _ => Task.CompletedTask, cancellation);
            Assert.Equal("WAL", result.Text);
            Assert.Equal(Sha256Hex.Of("WAL").Value, result.ResultSha256);
            Assert.Equal(new[] { "initialize", "notifications/initialized", "tools/list", "tools/call" }, methods);
        }
        finally
        {
            await fixture.StopAsync(CancellationToken.None);
        }
    }
}
