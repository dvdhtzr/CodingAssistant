using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Tests;

public sealed class ObservatorySanitizerTests
{
    [Fact]
    public void Detailed_text_requires_same_project_and_retains_complete_safe_segments()
    {
        var project = ProjectId.New();
        string[] segments = ["Implement a notes page.", "Use a heading and a form."];
        using var safe = CaptureSanitizer.Text(project, project, CaptureClassification.Context, segments, []);
        Assert.NotNull(safe);
        Assert.False(safe.Redacted);
        using var document = JsonDocument.Parse(safe.Bytes);
        Assert.Equal(segments, document.RootElement.GetProperty("segments").EnumerateArray().Select(e => e.GetString()));
        Assert.Null(CaptureSanitizer.Text(project, ProjectId.New(), CaptureClassification.Context, segments, []));
        Assert.Null(CaptureSanitizer.Text(project, project, CaptureClassification.ProviderRequest, segments, []));
        safe.Dispose();
        Assert.All(safe.Bytes.ToArray(), value => Assert.Equal((byte)0, value));
    }

    [Theory]
    [InlineData("Authorization: Bearer synthetic-canary")]
    [InlineData("<think>private reasoning</think>answer")]
    [InlineData("Read C:\\Users\\private\\file.txt")]
    [InlineData("https://localhost/path?secret=synthetic-canary")]
    [InlineData("{\"nested\":{\"password\":\"synthetic-canary\"}}")]
    [InlineData("{\"nested\":{\"session_token\":\"synthetic-canary\"}}")]
    [InlineData("{\"thinking\":\"synthetic-canary\"}")]
    [InlineData("{\"a\":1,\"a\":2}")]
    public void Suspicious_or_ambiguous_segments_are_omitted(string value)
    {
        var project = ProjectId.New();
        Assert.Null(CaptureSanitizer.Text(project, project, CaptureClassification.Response, [value], []));
    }

    [Fact]
    public void Known_secrets_are_detected_across_messages_and_decoded_nested_values()
    {
        var project = ProjectId.New();
        string[] known = ["synthetic-canary"];
        Assert.Null(CaptureSanitizer.Text(project, project, CaptureClassification.Context, ["synthetic-", "canary"], known));
        Assert.Null(CaptureSanitizer.Text(project, project, CaptureClassification.Context, ["synthetic ", "canary"], known));
        Assert.Null(CaptureSanitizer.Text(project, project, CaptureClassification.Response,
            ["""{"items":["synthetic-","canary"]}"""], known));
        Assert.Null(CaptureSanitizer.Text(project, project, CaptureClassification.Context,
            [new string('x', CaptureLimits.MaxCaptureBytes + 1)], known));
    }

    [Fact]
    public void Native_response_preserves_only_observed_allowlisted_fields()
    {
        var project = ProjectId.New();
        const string raw = """
            {"message":{"role":"assistant","content":"A notes page is ready.","thinking":"private-canary","tool_calls":[{"x":"private-canary"}]},
             "done":true,"done_reason":"stop","eval_count":17,"unknown":"private-canary"}
            """;
        using var safe = CaptureSanitizer.Provider(project, project, CaptureClassification.ProviderResponse, raw, ["private-canary"]);
        Assert.NotNull(safe);
        Assert.True(safe.Redacted);
        var text = Encoding.UTF8.GetString(safe.Bytes.Span);
        Assert.DoesNotContain("private-canary", text, StringComparison.Ordinal);
        Assert.DoesNotContain("thinking", text, StringComparison.Ordinal);
        Assert.DoesNotContain("tool_calls", text, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(safe.Bytes);
        Assert.Equal("A notes page is ready.", document.RootElement.GetProperty("message").GetProperty("content").GetString());
        Assert.Equal(17, document.RootElement.GetProperty("eval_count").GetInt32());
        Assert.False(document.RootElement.TryGetProperty("prompt_eval_count", out _));
    }

    [Fact]
    public void Detailed_prepared_keeps_safe_message_positions_without_exempting_hash_shaped_text()
    {
        var project = ProjectId.New();
        var body = JsonSerializer.Serialize(new
        {
            messages = new[]
            {
                new { role = "system", content = "Use the approved plan." },
                new { role = "user", content = "Create a notes page." },
                new { role = "user", content = new string('a', 64) },
                new { role = "user", content = "Use a form." },
            },
        });
        using var safe = CaptureSanitizer.DetailedPrepared(project, body, CaptureClassification.Context, []);
        Assert.NotNull(safe);
        Assert.True(safe.Redacted);
        using var document = JsonDocument.Parse(safe.Bytes);
        var messages = document.RootElement.GetProperty("messages");
        Assert.Equal(1, messages[0].GetProperty("index").GetInt32());
        Assert.Equal("Create a notes page.", messages[0].GetProperty("content").GetString());
        Assert.True(messages[1].GetProperty("omitted").GetBoolean());
        Assert.Equal(JsonValueKind.Null, messages[1].GetProperty("content").ValueKind);
        Assert.Equal("Use a form.", messages[2].GetProperty("content").GetString());
    }

    [Fact]
    public void Detailed_prepared_refuses_known_secret_split_across_roles()
    {
        var project = ProjectId.New();
        const string body = """
            {"messages":[{"role":"system","content":"synthetic-"},{"role":"user","content":"canary"}]}
            """;
        foreach (var classification in new[] { CaptureClassification.Instructions, CaptureClassification.Context })
        {
            using var safe = CaptureSanitizer.DetailedPrepared(project, body, classification, ["synthetic-canary"]);
            Assert.NotNull(safe);
            Assert.True(safe.Redacted);
            using var document = JsonDocument.Parse(safe.Bytes);
            var message = document.RootElement.GetProperty("messages")[0];
            Assert.True(message.GetProperty("omitted").GetBoolean());
            Assert.Equal(JsonValueKind.Null, message.GetProperty("content").ValueKind);
        }
    }

    [Fact]
    public void Detailed_prepared_refuses_unknown_long_token_split_across_roles_and_omissions()
    {
        var project = ProjectId.New();
        var body = JsonSerializer.Serialize(new
        {
            messages = new[]
            {
                new { role = "system", content = new string('a', 24) },
                new { role = "user", content = new string('c', 64) },
                new { role = "user", content = new string('b', 24) },
            },
        });
        foreach (var classification in new[] { CaptureClassification.Instructions, CaptureClassification.Context })
        {
            using var safe = CaptureSanitizer.DetailedPrepared(project, body, classification, []);
            Assert.NotNull(safe);
            Assert.True(safe.Redacted);
            using var document = JsonDocument.Parse(safe.Bytes);
            Assert.All(document.RootElement.GetProperty("messages").EnumerateArray(), message =>
            {
                Assert.True(message.GetProperty("omitted").GetBoolean());
                Assert.Equal(JsonValueKind.Null, message.GetProperty("content").ValueKind);
            });
        }
    }

    [Theory]
    [InlineData("MARKUP_STATIC_REFERENCES_ONLY")]
    [InlineData("SYNTAX_ONLY")]
    [InlineData("ECMA_STRUCTURE_ONLY+PYTHON_STRUCTURE_ONLY+MARKUP_STATIC_REFERENCES_ONLY")]
    public void Atlas_result_retains_validated_host_metadata_without_false_joined_tokens(string coverage)
    {
        var project = ProjectId.New();
        var revision = Sha256Hex.Of("fixture").Value;
        var inspection = new AtlasInspection("atlas.find_symbols", revision, 0);
        string ResultWithCoverage(string value) => JsonSerializer.Serialize(new
        {
            Name = inspection.Name,
            SourceRevision = revision,
            Coverage = value,
            ResultCount = 0,
            Symbols = Array.Empty<object>(),
            Relationships = Array.Empty<object>(),
            SourceEvidence = (object?)null,
        });

        var actual = ResultWithCoverage(coverage);
        using var safe = CaptureSanitizer.AtlasResult(project, inspection, actual, []);
        Assert.NotNull(safe);
        Assert.True(safe.Redacted);
        using var document = JsonDocument.Parse(safe.Bytes);
        Assert.Equal(inspection.Name, document.RootElement.GetProperty("name").GetString());
        Assert.Equal(coverage, document.RootElement.GetProperty("coverage").GetString());
        Assert.Equal(0, document.RootElement.GetProperty("resultCount").GetInt32());
        Assert.Empty(document.RootElement.GetProperty("symbols").EnumerateArray());
        Assert.False(document.RootElement.TryGetProperty("sourceRevision", out _));
        Assert.Null(CaptureSanitizer.AtlasResult(project, inspection, actual, [coverage]));
        Assert.Null(CaptureSanitizer.AtlasResult(project, inspection with { ResultCount = 1 }, actual, []));
        // Mutate the logical value before serialization; '+' may be JSON-escaped.
        var invalidCoverage = new string('x', 64);
        var invalid = ResultWithCoverage(invalidCoverage);
        using var invalidDocument = JsonDocument.Parse(invalid);
        Assert.Equal(invalidCoverage, invalidDocument.RootElement.GetProperty("Coverage").GetString());
        Assert.NotEqual(actual, invalid);
        Assert.Null(CaptureSanitizer.AtlasResult(project, inspection, invalid, []));
    }

    [Fact]
    public void Atlas_result_preserves_safe_nonempty_observed_evidence()
    {
        var project = ProjectId.New();
        var revision = Sha256Hex.Of("fixture").Value;
        var inspection = new AtlasInspection("atlas.find_symbols", revision, 1);
        var actual = JsonSerializer.Serialize(new
        {
            Name = inspection.Name,
            SourceRevision = revision,
            Coverage = "MARKUP_STATIC_REFERENCES_ONLY",
            ResultCount = 1,
            Symbols = new[] { new { Id = "file:abc123", Kind = "File", Name = "index.html", Path = "index.html", Line = 1 } },
            Relationships = Array.Empty<object>(),
            SourceEvidence = (object?)null,
        });
        using var safe = CaptureSanitizer.AtlasResult(project, inspection, actual, []);
        Assert.NotNull(safe);
        using var document = JsonDocument.Parse(safe.Bytes);
        var symbol = document.RootElement.GetProperty("symbols")[0];
        Assert.Equal("index.html", symbol.GetProperty("Name").GetString());
        Assert.Equal("index.html", symbol.GetProperty("Path").GetString());
    }

    [Fact]
    public void Atlas_result_refuses_unsafe_actual_symbol_payload()
    {
        var project = ProjectId.New();
        var revision = Sha256Hex.Of("fixture").Value;
        var inspection = new AtlasInspection("atlas.find_symbols", revision, 1);
        var actual = JsonSerializer.Serialize(new
        {
            Name = inspection.Name,
            SourceRevision = revision,
            Coverage = "MARKUP_STATIC_REFERENCES_ONLY",
            ResultCount = 1,
            Symbols = new[] { new { Name = "private-canary" } },
            Relationships = Array.Empty<object>(),
            SourceEvidence = (object?)null,
        });
        Assert.Null(CaptureSanitizer.AtlasResult(project, inspection, actual, ["private-canary"]));
    }

    [Fact]
    public void Native_request_preserves_safe_actual_fields_without_inventing_defaults()
    {
        var project = ProjectId.New();
        const string raw = """
            {"model":"qwen2.5-coder:14b","stream":false,"think":false,"format":"json",
             "messages":[{"role":"system","content":"Build the notes page."},{"role":"user","content":"Use a form."}],
             "options":{"temperature":0.2,"num_predict":8000}}
            """;
        using var safe = CaptureSanitizer.Provider(project, project, CaptureClassification.ProviderRequest, raw, []);
        Assert.NotNull(safe);
        Assert.False(safe.Redacted);
        using var document = JsonDocument.Parse(safe.Bytes);
        Assert.Equal("Build the notes page.", document.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal("Use a form.", document.RootElement.GetProperty("messages")[1].GetProperty("content").GetString());
        Assert.False(document.RootElement.GetProperty("options").TryGetProperty("num_ctx", out _));
    }

    [Fact]
    public void Native_request_omits_all_bodies_when_secret_is_split_between_messages()
    {
        var project = ProjectId.New();
        const string raw = """
            {"model":"qwen2.5-coder:14b","stream":false,"think":false,"format":"json",
             "messages":[{"role":"system","content":"synthetic-"},{"role":"user","content":"canary"}],
             "options":{"temperature":0.2,"num_predict":8000,"num_ctx":16384,"unknown":"private-canary"},
             "headers":{"Authorization":"private-canary"}}
            """;
        using var safe = CaptureSanitizer.Provider(project, project, CaptureClassification.ProviderRequest, raw, ["synthetic-canary"]);
        Assert.NotNull(safe);
        Assert.True(safe.Redacted);
        using var document = JsonDocument.Parse(safe.Bytes);
        Assert.All(document.RootElement.GetProperty("messages").EnumerateArray(),
            message => Assert.False(message.TryGetProperty("content", out _)));
        Assert.Equal(8000, document.RootElement.GetProperty("options").GetProperty("num_predict").GetInt32());
        Assert.DoesNotContain("canary", Encoding.UTF8.GetString(safe.Bytes.Span), StringComparison.Ordinal);
        Assert.Null(CaptureSanitizer.Provider(project, project, CaptureClassification.ProviderRequest,
            """{"messages":[],"messages":[]}""", []));
        Assert.Null(CaptureSanitizer.Provider(project, ProjectId.New(), CaptureClassification.ProviderRequest, raw, []));
    }
}
