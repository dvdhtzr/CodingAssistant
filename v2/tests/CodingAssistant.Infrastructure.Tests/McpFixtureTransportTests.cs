using System.Net;
using System.Text;
using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Capabilities;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Capabilities;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class McpFixtureTransportTests
{
    private static McpFixtureGrant Grant() => new(ProjectId.New(), HexId.New(), AgentRole.SoftwareEngineer,
        McpFixtureGrant.QualificationPurpose, 5197, "qwen3.5:9b", Sha256Hex.Of("model").Value);

    [Fact]
    public async Task Closed_protocol_round_trip_checks_current_authority_at_every_boundary()
    {
        var grant = Grant();
        using var handler = new Fixture();
        var checks = 0;
        var result = await new McpFixtureClient(handler).CallAsync(grant, grant.Confirmation(), "journal",
            _ =>
            {
                checks++;
                return Task.CompletedTask;
            }, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "initialize", "notifications/initialized", "tools/list", "tools/call" }, handler.Methods);
        Assert.Equal(5, checks);
        Assert.Equal("WAL", result.Text);
        Assert.Equal(Sha256Hex.Of("WAL").Value, result.ResultSha256);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    [InlineData(4, 3)]
    [InlineData(5, 4)]
    public async Task Revocation_prevents_next_request_or_discards_inflight_result(int revokeAt, int sent)
    {
        var grant = Grant();
        using var handler = new Fixture();
        var checks = 0;
        await Assert.ThrowsAsync<DomainException>(() => new McpFixtureClient(handler).CallAsync(grant,
            grant.Confirmation(), "journal", _ =>
            {
                if (++checks == revokeAt)
                {
                    throw new DomainException(ErrorCode.StaleRevision);
                }

                return Task.CompletedTask;
            }, TestContext.Current.CancellationToken));
        Assert.Equal(sent, handler.Methods.Count);
    }

    [Theory]
    [InlineData("redirect", 1)]
    [InlineData("session", 1)]
    [InlineData("wrong-server", 1)]
    [InlineData("schema-drift", 3)]
    [InlineData("extra-tool", 3)]
    [InlineData("oversized", 4)]
    [InlineData("malformed", 4)]
    [InlineData("tool-error", 4)]
    [InlineData("sse", 4)]
    public async Task Unsupported_or_invalid_protocol_stops_without_retry(string defect, int requests)
    {
        var grant = Grant();
        using var handler = new Fixture(defect);
        await Assert.ThrowsAsync<DomainException>(() => new McpFixtureClient(handler).CallAsync(grant,
            grant.Confirmation(), "journal", _ => Task.CompletedTask, TestContext.Current.CancellationToken));
        Assert.Equal(requests, handler.Methods.Count);
    }

    [Fact]
    public async Task Wrong_confirmation_and_arbitrary_arguments_have_no_network_side_effect()
    {
        var grant = Grant();
        using var handler = new Fixture();
        var client = new McpFixtureClient(handler);
        await Assert.ThrowsAsync<DomainException>(() => client.CallAsync(grant, "wrong",
            "journal", _ => Task.CompletedTask, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<DomainException>(() => client.CallAsync(grant, grant.Confirmation(),
            "../secret", _ => Task.CompletedTask, TestContext.Current.CancellationToken));
        Assert.Empty(handler.Methods);
    }

    [Fact]
    public async Task Owner_cancellation_during_discovery_prevents_tool_dispatch()
    {
        var grant = Grant();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var handler = new Fixture(cancel: source);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new McpFixtureClient(handler).CallAsync(grant,
            grant.Confirmation(), "journal", _ => Task.CompletedTask, source.Token));
        Assert.Equal(new[] { "initialize", "notifications/initialized", "tools/list" }, handler.Methods);
    }

    [Fact]
    public async Task Timeout_during_discovery_stops_without_tool_dispatch_or_retry()
    {
        var grant = Grant();
        using var handler = new Fixture("timeout");
        await Assert.ThrowsAsync<DomainException>(() => new McpFixtureClient(handler, TimeSpan.FromSeconds(3))
            .CallAsync(grant, grant.Confirmation(), "journal", _ => Task.CompletedTask,
                TestContext.Current.CancellationToken));
        Assert.Contains("tools/list", handler.Methods);
        Assert.DoesNotContain("tools/call", handler.Methods);
        Assert.Equal(3, handler.Methods.Count);
    }

    private sealed class Fixture(string? defect = null, CancellationTokenSource? cancel = null) : HttpMessageHandler
    {
        internal List<string> Methods { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(new Uri("http://127.0.0.1:5197/mcp"), request.RequestUri);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.Contains(request.Headers.Accept, value => value.MediaType == "application/json");
            Assert.Contains(request.Headers.Accept, value => value.MediaType == "text/event-stream");
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var root = document.RootElement;
            var method = root.GetProperty("method").GetString()!;
            Methods.Add(method);
            if (method == "initialize")
            {
                Assert.False(request.Headers.Contains("MCP-Protocol-Version"));
                Assert.Equal(McpFixtureProtocol.ProtocolVersion,
                    root.GetProperty("params").GetProperty("protocolVersion").GetString());
                if (defect == "redirect")
                {
                    return new HttpResponseMessage(HttpStatusCode.Redirect)
                    {
                        Headers = { Location = new Uri("https://example.org") },
                    };
                }

                var response = Json(new
                {
                    jsonrpc = "2.0",
                    id = 1,
                    result = new
                    {
                        protocolVersion = McpFixtureProtocol.ProtocolVersion,
                        serverInfo = new { name = defect == "wrong-server" ? "foreign" : McpFixtureProtocol.ServerName, version = McpFixtureProtocol.ServerVersion },
                        capabilities = new { tools = new { } },
                    },
                });
                if (defect == "session")
                {
                    response.Headers.Add("Mcp-Session-Id", "unapproved");
                }

                return response;
            }

            Assert.Equal(McpFixtureProtocol.ProtocolVersion, request.Headers.GetValues("MCP-Protocol-Version").Single());
            if (method == "notifications/initialized")
            {
                Assert.False(root.TryGetProperty("id", out _));
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }

            if (method == "tools/list")
            {
                if (defect == "timeout")
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                cancel?.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
                var definition = new
                {
                    name = McpFixtureProtocol.ToolName,
                    description = McpFixtureProtocol.Description,
                    inputSchema = defect == "schema-drift" ? JsonSerializer.SerializeToElement(new { type = "object" }) : McpFixtureProtocol.InputSchema(),
                    annotations = new { readOnlyHint = true, destructiveHint = false, openWorldHint = false },
                };
                return Json(new { jsonrpc = "2.0", id = 2, result = new { tools = defect == "extra-tool" ? new[] { definition, definition } : new[] { definition } } });
            }

            Assert.Equal("tools/call", method);
            var parameters = root.GetProperty("params");
            Assert.Equal(McpFixtureProtocol.ToolName, parameters.GetProperty("name").GetString());
            Assert.Equal("journal", parameters.GetProperty("arguments").GetProperty("factId").GetString());
            if (defect is "oversized" or "malformed" or "sse")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(defect == "oversized" ? new string('x', 16385) : "invalid",
                        Encoding.UTF8, defect == "sse" ? "text/event-stream" : "application/json"),
                };
            }

            return Json(new
            {
                jsonrpc = "2.0",
                id = 3,
                result = new { content = new[] { new { type = "text", text = "WAL" } }, isError = defect == "tool-error" },
            });
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json"),
        };
    }
}
