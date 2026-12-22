using System.Net;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Agents.Tests;

public sealed class CausalSelectionWireTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const string Model = "qwen2.5-coder:14b";

    [Fact]
    public async Task D12_3_causal_wire_uses_exact_schema_and_preserves_answer()
    {
        const string answer = """
            {"decision":"Unresolved","selectedIds":[],"consideredCounterevidenceIds":[]}
            """;
        var raw = " " + answer + "\n";
        using var handler = new OllamaChatClientTests.RecordingHandler(HttpStatusCode.OK,
            JsonSerializer.Serialize(new { done = true, done_reason = "stop", message = new { content = raw } }));
        using var client = new OllamaChatClient(Model, AgentPurpose.CausalEvidenceSelection,
            NullLogger<OllamaChatClient>.Instance, handler);
        var reply = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "fixture evidence")],
            new ChatOptions { Instructions = "fixture policy" }, Token);
        Assert.Equal(raw, reply.Text);
        Assert.Equal(new Uri("http://127.0.0.1:11434/api/chat"), handler.Uri);
        using var document = JsonDocument.Parse(handler.Body!);
        var root = document.RootElement;
        Assert.Equal(Model, root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.False(root.GetProperty("think").GetBoolean());
        Assert.False(root.TryGetProperty("tools", out _));
        var schema = root.GetProperty("format");
        Assert.Equal(CanonicalJson.Hash(CausalSelectionContract.ResponseSchema), CanonicalJson.Hash(schema));
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "decision", "selectedIds", "consideredCounterevidenceIds" },
            schema.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
        var properties = schema.GetProperty("properties");
        Assert.Equal(new[] { "ReviewCandidates", "Unresolved" },
            properties.GetProperty("decision").GetProperty("enum").EnumerateArray().Select(item => item.GetString()));
        foreach (var name in new[] { "selectedIds", "consideredCounterevidenceIds" })
        {
            var array = properties.GetProperty(name);
            Assert.Equal(128, array.GetProperty("maxItems").GetInt32());
            Assert.True(array.GetProperty("uniqueItems").GetBoolean());
            Assert.Equal("^[a-f0-9]{64}$", array.GetProperty("items").GetProperty("pattern").GetString());
        }

        Assert.Equal(0.0, root.GetProperty("options").GetProperty("temperature").GetDouble());
        Assert.Equal(12288, root.GetProperty("options").GetProperty("num_predict").GetInt32());
        Assert.Equal(32768, root.GetProperty("options").GetProperty("num_ctx").GetInt32());

        // Planning retains generic JSON; file QA and the Lead review each have their own explicit
        // schema, and must not inherit the causal selection schema.
        Assert.Equal("json", OllamaChatClient.ResponseFormat(AgentPurpose.TechnicalLead));
        var qaSchema = JsonSerializer.SerializeToElement(OllamaChatClient.ResponseFormat(AgentPurpose.QaEngineer));
        Assert.Equal("object", qaSchema.GetProperty("type").GetString());
        Assert.False(qaSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "summary", "findings", "manualChecks", "implementationEvidence", "crossFileObservations" },
            qaSchema.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
        Assert.NotEqual(CanonicalJson.Hash(schema), CanonicalJson.Hash(qaSchema));
        var leadSchema = JsonSerializer.SerializeToElement(OllamaChatClient.ResponseFormat(AgentPurpose.LeadSoftwareEngineer));
        Assert.NotEqual(CanonicalJson.Hash(schema), CanonicalJson.Hash(leadSchema));
        Assert.NotEqual(CanonicalJson.Hash(qaSchema), CanonicalJson.Hash(leadSchema));
    }

    [Fact]
    public void D12_3_causal_wire_rejects_incomplete_and_tool_responses()
    {
        const string truncated = """{"done":true,"done_reason":"length","message":{"content":"{}"}}""";
        Assert.Equal(ErrorCode.ModelOutputTruncated, Assert.Throws<DomainException>(() =>
            OllamaResponse.ReadAssistantContent(truncated, AgentPurpose.CausalEvidenceSelection)).Error);
        foreach (var payload in new[]
        {
            """{"done":false,"done_reason":"stop","message":{"content":"{}"}}""",
            """{"done":true,"message":{"content":"{}"}}""",
            """{"done":true,"done_reason":"other","message":{"content":"{}"}}""",
            """{"done":true,"done_reason":"stop","message":{"content":"{}","tool_calls":[]}}""",
        })
        {
            Assert.Equal(ErrorCode.ModelOutputRejected, Assert.Throws<DomainException>(() =>
                OllamaResponse.ReadAssistantContent(payload, AgentPurpose.CausalEvidenceSelection)).Error);
        }

        const string malformed = """{"done":true,"done_reason":"stop","message":{"content":"not JSON"}}""";
        Assert.Equal("not JSON", OllamaResponse.ReadAssistantContent(malformed, AgentPurpose.CausalEvidenceSelection));
    }

    [Fact]
    public async Task D12_3_causal_purpose_cannot_dispatch_through_generic_invoker()
    {
        // Null dependencies intentionally prove rejection precedes even lease admission.
        var invoker = new AgentInvoker(null!, null!, null!);
        var hash = Sha256Hex.Of("fixture").Value;
        var call = new AgentCall(ProjectId.Parse(HexId.New()), AgentRole.LeadSoftwareEngineer,
            AgentPurpose.CausalEvidenceSelection, Model, "fixture", hash, "fixture policy", [])
        {
            ExpectedModelDigest = hash,
        };
        Assert.Equal(ErrorCode.DelegationNotAuthorized, (await Assert.ThrowsAsync<DomainException>(() =>
            invoker.InvokeAsync(call, Token))).Error);
        Assert.Equal(ErrorCode.DelegationNotAuthorized, (await Assert.ThrowsAsync<DomainException>(() =>
            invoker.InvokeBoundAsync(call, hash, Token))).Error);
    }
}
