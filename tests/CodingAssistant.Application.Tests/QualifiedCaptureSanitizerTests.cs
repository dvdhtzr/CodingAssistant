using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Tests;

public sealed class QualifiedCaptureSanitizerTests
{
    private const string Request = """
        {"model":"local:7b","stream":true,"think":false,"options":{"temperature":0.2,"num_predict":8000,"num_ctx":16384},
         "messages":[{"role":"system","content":"Use a notes form."},{"role":"user","content":"Add a save button."},
          {"role":"assistant","content":"","tool_calls":[{"type":"function","function":{"name":"atlas_find_symbols","arguments":{"query":"notes"},"index":0}}]},
          {"role":"tool","tool_name":"atlas_find_symbols","content":"No matching symbols."}],
         "tools":[{"type":"function","function":{"name":"atlas_find_symbols"}},
          {"type":"function","function":{"name":"atlas_get_relationships"}},
          {"type":"function","function":{"name":"atlas_source_excerpt"}}]}
        """;

    [Fact]
    public void Actual_selected_native_request_fields_roundtrip_without_invented_envelope()
    {
        var project = ProjectId.New();
        var round = Answer("A notes form is ready.");
        using var request = CaptureSanitizer.QualifiedRequest(project, round, CaptureClassification.ProviderRequest, []);
        Assert.NotNull(request);
        using var document = JsonDocument.Parse(request.Bytes);
        var root = document.RootElement;
        Assert.Equal("QualifiedRequestFields", root.GetProperty("projection").GetString());
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.False(root.TryGetProperty("tools", out _)); // Only actual advertised names are retained.
        Assert.Equal(3, root.GetProperty("advertisedTools").GetArrayLength());
        var messages = root.GetProperty("messages");
        Assert.Equal("notes", messages[2].GetProperty("tool_calls")[0].GetProperty("function")
            .GetProperty("arguments").GetProperty("query").GetString());
        Assert.Equal("atlas_find_symbols", messages[3].GetProperty("tool_name").GetString());
        Assert.Equal("No matching symbols.", messages[3].GetProperty("content").GetString());
        Assert.True(Readback(project, CaptureClassification.ProviderRequest, request, []));
        using var detailed = CaptureSanitizer.QualifiedRequest(project, round, CaptureClassification.Context, []);
        Assert.NotNull(detailed);
        using var context = JsonDocument.Parse(detailed.Bytes);
        Assert.True(context.RootElement.GetProperty("messages")[1].GetProperty("omitted").GetBoolean());
        Assert.Equal("tool", context.RootElement.GetProperty("messages")[2].GetProperty("role").GetString());
        Assert.True(Readback(project, CaptureClassification.Context, detailed, []));
        Assert.False(Readback(project, CaptureClassification.ProviderRequest, request, ["No matching symbols."]));
    }

    [Fact]
    public void Split_known_value_across_native_argument_and_text_omits_all_bodies()
    {
        var project = ProjectId.New();
        var unsafeRequest = Request.Replace("Add a save button.", "private-", StringComparison.Ordinal)
            .Replace("\"notes\"", "\"canary\"", StringComparison.Ordinal);
        var round = Answer("Safe answer.") with { RequestBody = unsafeRequest };
        using var safe = CaptureSanitizer.QualifiedRequest(project, round, CaptureClassification.ProviderRequest, ["private-canary"]);
        Assert.NotNull(safe);
        using var document = JsonDocument.Parse(safe.Bytes);
        foreach (var row in document.RootElement.GetProperty("messages").EnumerateArray())
        {
            Assert.True(row.GetProperty("omitted").GetBoolean());
            Assert.False(row.TryGetProperty("content", out _));
            Assert.False(row.TryGetProperty("tool_calls", out _));
        }

        Assert.True(Readback(project, CaptureClassification.ProviderRequest, safe, ["private-canary"]));
        using var context = CaptureSanitizer.QualifiedRequest(project, round, CaptureClassification.Context, ["private-canary"]);
        Assert.NotNull(context);
        using var detailed = JsonDocument.Parse(context.Bytes);
        Assert.All(detailed.RootElement.GetProperty("messages").EnumerateArray(),
            row => Assert.True(row.GetProperty("omitted").GetBoolean()));
    }

    [Theory]
    [InlineData("Authorization: Bearer private-canary")]
    [InlineData("""{"nested":{"password":"hidden"}}""")]
    [InlineData("<think>private reasoning</think>")]
    public void Complete_unsafe_answer_is_omitted_but_actual_terminal_metrics_remain(string answer)
    {
        var project = ProjectId.New();
        using var response = CaptureSanitizer.QualifiedResponse(project, Answer(answer), ["private-canary"]);
        Assert.NotNull(response);
        using var document = JsonDocument.Parse(response.Bytes);
        var root = document.RootElement;
        Assert.Equal(JsonValueKind.Null, root.GetProperty("assembledAnswer").ValueKind);
        Assert.Equal(2, root.GetProperty("frames").GetInt32());
        Assert.Equal(17, root.GetProperty("eval_count").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("prompt_eval_count").ValueKind);
        Assert.True(Readback(project, CaptureClassification.ProviderResponse, response, ["private-canary"]));
    }

    [Fact]
    public void Native_tool_only_projection_is_not_an_answer_and_rechecks_current_secrets_and_shape()
    {
        var project = ProjectId.New();
        var round = Answer("Unused") with
        {
            Answer = null,
            AnswerCharacters = 0,
            Call = new QualifiedNativeCall("atlas_source_excerpt", "symbolId", "notes", null),
        };
        using var response = CaptureSanitizer.QualifiedResponse(project, round, []);
        Assert.NotNull(response);
        using var document = JsonDocument.Parse(response.Bytes);
        Assert.False(document.RootElement.TryGetProperty("assembledAnswer", out _));
        Assert.Equal("notes", document.RootElement.GetProperty("nativeCall").GetProperty("argument").GetString());
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("nativeCall").GetProperty("providerIndex").ValueKind);
        Assert.True(Readback(project, CaptureClassification.ProviderResponse, response, []));
        Assert.False(Readback(project, CaptureClassification.ProviderResponse, response, ["notes"]));
        var mutated = JsonNode.Parse(response.Bytes.Span)!.AsObject();
        mutated["nativeCall"]!["name"] = "shell";
        Assert.False(ReadbackJson(project, CaptureClassification.ProviderResponse, mutated.ToJsonString()));
        mutated["nativeCall"]!["name"] = "atlas_source_excerpt";
        mutated["thinking"] = "arbitrary";
        Assert.False(ReadbackJson(project, CaptureClassification.ProviderResponse, mutated.ToJsonString()));
    }

    [Fact]
    public void Oversized_or_inconsistent_round_never_produces_a_capture()
    {
        var project = ProjectId.New();
        var round = Answer("Safe answer.");
        Assert.Null(CaptureSanitizer.QualifiedResponse(project, round with { RequestBody = new string('x', 256 * 1024) }, []));
        Assert.Null(CaptureSanitizer.QualifiedResponse(project, round with { Frames = 8193 }, []));
        Assert.Null(CaptureSanitizer.QualifiedResponse(project, round with { AnswerCharacters = 0 }, []));
        Assert.Null(CaptureSanitizer.QualifiedRequest(project, round with
        {
            RequestBody = Request.Replace("\"query\":\"notes\"", "\"query\":\"notes\",\"extra\":\"value\"", StringComparison.Ordinal),
        }, CaptureClassification.ProviderRequest, []));
    }

    private static QualifiedRoundContent Answer(string answer) =>
        new(Request, true, 512, 2, answer.Length, answer, null, null, 17, 1000, null, null, 500);

    private static bool Readback(ProjectId project, CaptureClassification classification, SanitizedCapture capture,
        IReadOnlyList<string> secrets)
    {
        using var document = JsonDocument.Parse(capture.Bytes);
        return CaptureSanitizer.SafeReadback(Identity(project, classification, capture.Bytes.Length, capture.Redacted),
            document.RootElement, secrets);
    }

    private static bool ReadbackJson(ProjectId project, CaptureClassification classification, string json)
    {
        using var document = JsonDocument.Parse(json);
        return CaptureSanitizer.SafeReadback(Identity(project, classification, json.Length, true), document.RootElement, []);
    }

    private static CaptureIdentity Identity(ProjectId project, CaptureClassification classification, int length, bool redacted)
    {
        var now = DateTimeOffset.UtcNow;
        return new(project, HexId.New(), HexId.New(), 1, null, 1, RecordingLevel.FullProtocol, classification,
            now, now.AddDays(1), redacted, false, length);
    }
}
