using System.Net;
using System.Text;
using System.Text.Json;
using CodingAssistant.Domain.Capabilities;

namespace CodingAssistant.Host.Capabilities;

/// <summary>Explicitly launched, inert fixture; no access to project storage, agent services or host tools.</summary>
internal static class McpFixtureServer
{
    internal static WebApplication Create(int port, string journalFact)
    {
        if ((port != 0 && (port is < 1024 or > 65535 || port == 11434)) ||
            string.IsNullOrWhiteSpace(journalFact) || Encoding.UTF8.GetByteCount(journalFact) > McpFixtureProtocol.MaximumTextBytes)
        {
            throw new ArgumentException("Invalid MCP fixture configuration.");
        }

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            // Ignore configured Kestrel endpoints: the isolated fixture must never inherit extra listeners.
            options.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
            options.Listen(IPAddress.Loopback, port);
            options.Limits.MaxRequestBodySize = 4096;
            options.AddServerHeader = false;
        });
        var app = builder.Build();
        app.MapPost("/mcp", (HttpContext context) => HandleAsync(context, journalFact));
        return app;
    }

    private static async Task HandleAsync(HttpContext context, string journalFact)
    {
        // This is a local server-to-server fixture. Browser Origin, arbitrary Host and non-loopback
        // callers are refused. No CORS, cookies, credentials, sessions or network access.
        if (context.Connection.RemoteIpAddress?.Equals(IPAddress.Loopback) != true ||
            context.Request.Host.Host != "127.0.0.1" ||
            context.Request.Headers.ContainsKey("Origin") || context.Request.Headers.ContainsKey("Cookie") ||
            context.Request.Headers.ContainsKey("Authorization") || context.Request.Headers.ContainsKey("Mcp-Session-Id") ||
            !context.Request.HasJsonContentType())
        {
            context.Response.StatusCode = 403;
            return;
        }

        try
        {
            using var document = await JsonDocument.ParseAsync(context.Request.Body, new JsonDocumentOptions { MaxDepth = 8 },
                context.RequestAborted);
            var root = document.RootElement;
            _ = Domain.Primitives.CanonicalJson.Canonicalize(root);
            if (root.ValueKind != JsonValueKind.Object || root.GetProperty("jsonrpc").GetString() != "2.0")
            {
                throw new JsonException();
            }

            var method = root.GetProperty("method").GetString();
            if (method != "initialize" &&
                context.Request.Headers["MCP-Protocol-Version"].ToString() != McpFixtureProtocol.ProtocolVersion)
            {
                throw new JsonException();
            }

            switch (method)
            {
                case "initialize":
                    RequireFields(root, "jsonrpc", "id", "method", "params");
                    RequireId(root, 1);
                    if (root.GetProperty("params").GetProperty("protocolVersion").GetString() != McpFixtureProtocol.ProtocolVersion)
                    {
                        throw new JsonException();
                    }

                    await RespondAsync(context, 1, new
                    {
                        protocolVersion = McpFixtureProtocol.ProtocolVersion,
                        serverInfo = new { name = McpFixtureProtocol.ServerName, version = McpFixtureProtocol.ServerVersion },
                        capabilities = new { tools = new { } },
                    });
                    break;
                case "notifications/initialized":
                    RequireFields(root, "jsonrpc", "method");
                    context.Response.StatusCode = 202;
                    break;
                case "tools/list":
                    RequireFields(root, "jsonrpc", "id", "method", "params");
                    RequireId(root, 2);
                    RequireFields(root.GetProperty("params"));
                    await RespondAsync(context, 2, new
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
                    });
                    break;
                case "tools/call":
                    RequireFields(root, "jsonrpc", "id", "method", "params");
                    RequireId(root, 3);
                    var parameters = root.GetProperty("params");
                    RequireFields(parameters, "name", "arguments");
                    var arguments = parameters.GetProperty("arguments");
                    RequireFields(arguments, "factId");
                    var fact = arguments.GetProperty("factId").GetString();
                    if (parameters.GetProperty("name").GetString() != McpFixtureProtocol.ToolName ||
                        fact is not ("storage" or "journal"))
                    {
                        throw new JsonException();
                    }

                    await RespondAsync(context, 3, new
                    {
                        content = new[] { new { type = "text", text = fact == "journal" ? journalFact : "SQLite" } },
                        isError = false,
                    });
                    break;
                default:
                    throw new JsonException();
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or Domain.DomainException)
        {
            context.Response.StatusCode = 400;
        }
    }

    private static void RequireId(JsonElement root, int expected)
    {
        if (!root.GetProperty("id").TryGetInt32(out var id) || id != expected)
        {
            throw new JsonException();
        }
    }

    private static void RequireFields(JsonElement element, params string[] fields)
    {
        if (element.ValueKind != JsonValueKind.Object || element.EnumerateObject().Count() != fields.Length ||
            fields.Any(field => !element.TryGetProperty(field, out _)))
        {
            throw new JsonException();
        }
    }

    private static Task RespondAsync<T>(HttpContext context, int id, T result) =>
        context.Response.WriteAsJsonAsync(new { jsonrpc = "2.0", id, result }, context.RequestAborted);
}
