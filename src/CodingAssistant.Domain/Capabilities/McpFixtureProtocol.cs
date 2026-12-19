using System.Text;
using System.Text.Json;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Capabilities;

/// <summary>AK2 qualification-only grant binding. A preview is not durable admission or production permission.</summary>
public sealed record McpFixtureGrant(ProjectId ProjectId, string GrantId, AgentRole Role, string Purpose,
    int Port, string Model, string ModelDigest)
{
    public const string QualificationPurpose = "AK2.ReadOnlyFixture";

    public string ApprovalSha256()
    {
        _ = ProjectId.Parse(ProjectId.Value);
        _ = HexId.Require(GrantId);
        _ = ModelName.Require(Model);
        _ = Sha256Hex.Parse(ModelDigest);
        if (Role != AgentRole.SoftwareEngineer || Purpose != QualificationPurpose ||
            Port is < 1024 or > 65535 || Port == 11434)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return CanonicalJson.Hash(new
        {
            protocol = "codingassistant-mcp-fixture-grant-v1",
            projectId = ProjectId.Value,
            GrantId,
            Role,
            Purpose,
            endpoint = Endpoint,
            Model,
            ModelDigest,
            McpFixtureProtocol.ProtocolVersion,
            McpFixtureProtocol.ServerName,
            McpFixtureProtocol.ServerVersion,
            McpFixtureProtocol.ToolName,
            schema = McpFixtureProtocol.SchemaSha256,
        }).Value;
    }

    public string Endpoint => FormattableString.Invariant($"http://127.0.0.1:{Port}/mcp");

    public string Confirmation() => "APPROVE MCP FIXTURE " + ApprovalSha256();

    public void Require(string? confirmation)
    {
        if (confirmation != Confirmation())
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }
    }
}

/// <summary>Closed MCP 2025-11-25 JSON fixture vocabulary. No generic schema execution or IO.</summary>
public static class McpFixtureProtocol
{
    public const string ProtocolVersion = "2025-11-25";
    public const string ServerName = "codingassistant-ak2-fixture";
    public const string ServerVersion = "1";
    public const string ToolName = "lookup_fixture_fact";
    public const string Description = "Read one inert fixture fact by its fixed identifier.";
    public const int MaximumResponseBytes = 16 * 1024;
    public const int MaximumTextBytes = 2048;

    private const string Schema = """
        {"type":"object","properties":{"factId":{"type":"string","enum":["storage","journal"]}},"required":["factId"],"additionalProperties":false}
        """;

    public static string SchemaSha256 => CanonicalJson.Hash(InputSchema()).Value;

    public static JsonElement InputSchema()
    {
        using var document = JsonDocument.Parse(Schema);
        return document.RootElement.Clone();
    }

    public static void RequireArgument(string factId)
    {
        if (factId is not ("storage" or "journal"))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }

    public static void RequireInitialized(JsonElement reply)
    {
        var result = Result(reply, 1);
        RequireFields(result, "protocolVersion", "serverInfo", "capabilities");
        var server = result.GetProperty("serverInfo");
        RequireFields(server, "name", "version");
        var capabilities = result.GetProperty("capabilities");
        RequireFields(capabilities, "tools");
        RequireFields(capabilities.GetProperty("tools"));
        if (!IsString(result.GetProperty("protocolVersion"), ProtocolVersion) ||
            !IsString(server.GetProperty("name"), ServerName) ||
            !IsString(server.GetProperty("version"), ServerVersion))
        {
            throw Rejected();
        }
    }

    public static void RequireDiscovery(JsonElement reply)
    {
        var result = Result(reply, 2);
        RequireFields(result, "tools");
        var tools = result.GetProperty("tools");
        if (tools.ValueKind != JsonValueKind.Array || tools.GetArrayLength() != 1)
        {
            throw Rejected();
        }

        var tool = tools[0];
        RequireFields(tool, "name", "description", "inputSchema", "annotations");
        var annotations = tool.GetProperty("annotations");
        RequireFields(annotations, "readOnlyHint", "destructiveHint", "openWorldHint");
        if (!IsString(tool.GetProperty("name"), ToolName) ||
            !IsString(tool.GetProperty("description"), Description) ||
            CanonicalJson.Hash(tool.GetProperty("inputSchema")).Value != SchemaSha256 ||
            annotations.GetProperty("readOnlyHint").ValueKind != JsonValueKind.True ||
            annotations.GetProperty("destructiveHint").ValueKind != JsonValueKind.False ||
            annotations.GetProperty("openWorldHint").ValueKind != JsonValueKind.False)
        {
            throw Rejected();
        }
    }

    public static string ReadToolResult(JsonElement reply)
    {
        var result = Result(reply, 3);
        RequireFields(result, "content", "isError");
        var content = result.GetProperty("content");
        if (result.GetProperty("isError").ValueKind != JsonValueKind.False ||
            content.ValueKind != JsonValueKind.Array || content.GetArrayLength() != 1)
        {
            throw Rejected();
        }

        var item = content[0];
        RequireFields(item, "type", "text");
        var text = item.GetProperty("text");
        if (!IsString(item.GetProperty("type"), "text") || text.ValueKind != JsonValueKind.String ||
            text.GetString() is not { } value || string.IsNullOrWhiteSpace(value) ||
            Encoding.UTF8.GetByteCount(value) > MaximumTextBytes)
        {
            throw Rejected();
        }

        return value;
    }

    private static JsonElement Result(JsonElement reply, int expectedId)
    {
        // Canonicalization rejects duplicate keys at every nesting level.
        _ = CanonicalJson.Canonicalize(reply);
        RequireFields(reply, "jsonrpc", "id", "result");
        var id = reply.GetProperty("id");
        if (!IsString(reply.GetProperty("jsonrpc"), "2.0") ||
            id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var number) || number != expectedId)
        {
            throw Rejected();
        }

        return reply.GetProperty("result");
    }

    private static bool IsString(JsonElement element, string value) =>
        element.ValueKind == JsonValueKind.String && element.GetString() == value;

    private static void RequireFields(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            element.EnumerateObject().Count() != names.Length ||
            names.Any(name => !element.TryGetProperty(name, out _)))
        {
            throw Rejected();
        }
    }

    private static DomainException Rejected() => new(ErrorCode.ModelOutputRejected);
}
