using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Capabilities;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Capabilities;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Capabilities;

/// <summary>Qualification-only MCP JSON transport. The host must own the current grant
/// and consume a durable dispatch receipt before invoking this adapter. No generic MCP server support.</summary>
internal sealed class McpFixtureClient(HttpMessageHandler? handler = null, TimeSpan? testDeadline = null) : IMcpFixtureTransport
{
    public async Task<(string Text, string ResultSha256)> CallAsync(McpFixtureGrant grant,
        string confirmation, string factId, Func<CancellationToken, Task> requireCurrent,
        CancellationToken cancellation)
    {
        grant.Require(confirmation);
        McpFixtureProtocol.RequireArgument(factId);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var maximum = TimeSpan.FromSeconds(10);
        var limit = testDeadline ?? maximum;
        if (limit <= TimeSpan.Zero || limit > maximum)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        deadline.CancelAfter(limit);
        var token = deadline.Token;
        using var client = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            UseDefaultCredentials = false,
        }, disposeHandler: handler is null)
        {
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = McpFixtureProtocol.MaximumResponseBytes,
        };
        var endpoint = new Uri(grant.Endpoint, UriKind.Absolute);

        try
        {
            await requireCurrent(token);
            token.ThrowIfCancellationRequested();
            var initialized = await PostAsync(client, endpoint, new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "initialize",
                @params = new
                {
                    protocolVersion = McpFixtureProtocol.ProtocolVersion,
                    capabilities = new { },
                    clientInfo = new { name = "CodingAssistant", version = "1" },
                },
            }, false, false, token);
            McpFixtureProtocol.RequireInitialized(initialized);

            await requireCurrent(token);
            token.ThrowIfCancellationRequested();
            _ = await PostAsync(client, endpoint, new
            {
                jsonrpc = "2.0",
                method = "notifications/initialized",
            }, true, true, token);

            await requireCurrent(token);
            token.ThrowIfCancellationRequested();
            var discovery = await PostAsync(client, endpoint, new
            {
                jsonrpc = "2.0",
                id = 2,
                method = "tools/list",
                @params = new { },
            }, true, false, token);
            McpFixtureProtocol.RequireDiscovery(discovery);

            await requireCurrent(token);
            token.ThrowIfCancellationRequested();
            var result = await PostAsync(client, endpoint, new
            {
                jsonrpc = "2.0",
                id = 3,
                method = "tools/call",
                @params = new { name = McpFixtureProtocol.ToolName, arguments = new { factId } },
            }, true, false, token);
            var text = McpFixtureProtocol.ReadToolResult(result);
            await requireCurrent(token);
            token.ThrowIfCancellationRequested();
            return (text, Sha256Hex.Of(text).Value);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }
    }

    private static async Task<JsonElement> PostAsync<T>(HttpClient client, Uri endpoint, T body,
        bool initialized, bool notification, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (initialized)
        {
            request.Headers.Add("MCP-Protocol-Version", McpFixtureProtocol.ProtocolVersion);
        }

        using var response = await client.SendAsync(request, token);
        // This deliberately supports only the stateless JSON fixture, not SSE or sessions.
        if (response.Headers.Contains("Mcp-Session-Id") ||
            response.StatusCode != (notification ? HttpStatusCode.Accepted : HttpStatusCode.OK))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        var payload = await response.Content.ReadAsByteArrayAsync(token);
        if (notification)
        {
            if (payload.Length != 0)
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            return default;
        }

        if (payload.Length is < 1 or > McpFixtureProtocol.MaximumResponseBytes ||
            response.Content.Headers.ContentType?.MediaType != "application/json")
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 16 });
        return document.RootElement.Clone();
    }
}
