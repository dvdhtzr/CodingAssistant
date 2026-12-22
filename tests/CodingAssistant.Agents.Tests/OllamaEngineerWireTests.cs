using System.Net;
using System.Text;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Domain;

namespace CodingAssistant.Agents.Tests;

public sealed class OllamaEngineerWireTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const string Model = "qwen2.5-coder:14b";
    private static readonly OllamaEngineerWireMessage[] Initial = [new("system", "policy"), new("user", "task")];
    private static readonly OllamaNativeCall Call = new("atlas_find_symbols", "query", "fixture", 0);

    [Fact]
    public async Task Streaming_only_retains_json_format_and_uses_fixed_loopback_without_tools()
    {
        using var handler = new Handler("""{"done":true,"done_reason":"stop","message":{"role":"assistant","content":"{}"}}""");
        var round = await new OllamaEngineerRoundTransport(handler).SendAsync(Model, Initial, true, false, false, Token);
        Assert.Equal("{}", round.Answer);
        Assert.Equal(new Uri("http://127.0.0.1:11434/api/chat"), handler.Uri);
        using var document = JsonDocument.Parse(handler.Body!);
        var root = document.RootElement;
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.False(root.GetProperty("think").GetBoolean());
        Assert.Equal("json", root.GetProperty("format").GetString());
        Assert.False(root.TryGetProperty("tools", out _));
        Assert.Equal(8000, root.GetProperty("options").GetProperty("num_predict").GetInt32());
        Assert.Equal(16384, root.GetProperty("options").GetProperty("num_ctx").GetInt32());
    }

    [Fact]
    public async Task Native_round_and_continuation_keep_structured_assistant_call_and_tool_role()
    {
        using var handler = new Handler("""{"done":true,"done_reason":"stop","message":{"role":"assistant","content":"","tool_calls":[{"type":"function","function":{"index":0,"name":"atlas_find_symbols","arguments":{"query":"fixture"}}}]}}""",
            "application/json");
        var round = await new OllamaEngineerRoundTransport(handler).SendAsync(Model, Initial, false, true, true, Token);
        Assert.Null(round.Answer);
        Assert.Equal(Call, round.ToolCall);
        using var initial = JsonDocument.Parse(handler.Body!);
        var definitions = initial.RootElement.GetProperty("tools");
        Assert.Equal(3, definitions.GetArrayLength());
        Assert.False(initial.RootElement.TryGetProperty("format", out _));
        Assert.False(definitions[0].GetProperty("function").GetProperty("parameters").GetProperty("additionalProperties").GetBoolean());
        OllamaEngineerWireMessage[] history =
        [
            .. Initial,
            new("assistant", "", round.ToolCall),
            new("tool", "{\"resultCount\":0}", ToolName: Call.Name),
        ];
        using var nextHandler = new Handler("""{"done":true,"done_reason":"stop","message":{"role":"assistant","content":"{}"}}""");
        var next = await new OllamaEngineerRoundTransport(nextHandler).SendAsync(Model, history, true, true, true, Token);
        Assert.Equal("{}", next.Answer);
        using var continuation = JsonDocument.Parse(nextHandler.Body!);
        var messages = continuation.RootElement.GetProperty("messages");
        Assert.Equal("assistant", messages[2].GetProperty("role").GetString());
        var function = messages[2].GetProperty("tool_calls")[0].GetProperty("function");
        Assert.Equal(Call.Name, function.GetProperty("name").GetString());
        Assert.Equal(Call.Argument, function.GetProperty("arguments").GetProperty("query").GetString());
        Assert.Equal("tool", messages[3].GetProperty("role").GetString());
        Assert.Equal(Call.Name, messages[3].GetProperty("tool_name").GetString());
    }

    [Fact]
    public async Task Invalid_history_and_unadmitted_tools_do_not_send_a_request()
    {
        using var handler = new Handler("");
        var transport = new OllamaEngineerRoundTransport(handler);
        await Assert.ThrowsAsync<DomainException>(() => transport.SendAsync(Model, Initial, true, false, true, Token));
        await Assert.ThrowsAsync<DomainException>(() => transport.SendAsync(Model,
            [.. Initial, new("tool", "result", ToolName: Call.Name)], true, true, true, Token));
        await Assert.ThrowsAsync<DomainException>(() => transport.SendAsync(Model,
            [.. Initial, new("assistant", "", Call)], true, true, true, Token));
        await Assert.ThrowsAsync<DomainException>(() => transport.SendAsync(Model,
            [.. Initial, new("assistant", "", Call), new("tool", "result", ToolName: "different")], true, true, true, Token));
        await Assert.ThrowsAsync<DomainException>(() => transport.SendAsync(Model,
            [.. Initial, new("assistant", "", Call), new("tool", new string('é', 9000), ToolName: Call.Name)], true, true, true, Token));
        await Assert.ThrowsAsync<DomainException>(() => transport.SendAsync(Model,
            [.. Initial, new("assistant", "", Call), new("tool", "result", ToolName: Call.Name)], true, false, false, Token));
        Assert.Null(handler.Uri);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "MODEL_NOT_INSTALLED")]
    [InlineData(HttpStatusCode.Redirect, "LOCAL_MODEL_UNAVAILABLE")]
    [InlineData(HttpStatusCode.InternalServerError, "LOCAL_MODEL_UNAVAILABLE")]
    public async Task Http_errors_map_to_safe_codes(HttpStatusCode status, string code)
    {
        using var handler = new Handler("private error", status: status);
        var error = await Assert.ThrowsAsync<DomainException>(() =>
            new OllamaEngineerRoundTransport(handler).SendAsync(Model, Initial, true, false, false, Token));
        Assert.Equal(code, error.Error.Code);
    }

    [Fact]
    public async Task Repeated_token_abort_is_an_aborted_answer()
    {
        using var handler = new Handler("""{"error":"prediction aborted, token repeat limit reached"}""",
            status: HttpStatusCode.InternalServerError);
        var error = await Assert.ThrowsAsync<DomainException>(() =>
            new OllamaEngineerRoundTransport(handler).SendAsync(Model, Initial, true, false, false, Token));
        Assert.Equal(ErrorCode.ModelOutputAborted, error.Error);
    }

    [Fact]
    public async Task Unqualified_content_type_and_tool_after_budget_are_denied()
    {
        using var wrongType = new Handler("{}", "text/html");
        Assert.Equal(ErrorCode.ModelOutputRejected, (await Assert.ThrowsAsync<DomainException>(() =>
            new OllamaEngineerRoundTransport(wrongType).SendAsync(Model, Initial, true, false, false, Token))).Error);
        using var handler = new Handler("");
        OllamaEngineerWireMessage[] history =
        [
            .. Initial, new("assistant", "", Call), new("tool", "result", ToolName: Call.Name),
            new("assistant", "", Call with { Argument = "other" }), new("tool", "result", ToolName: Call.Name),
        ];
        await Assert.ThrowsAsync<DomainException>(() =>
            new OllamaEngineerRoundTransport(handler).SendAsync(Model, history, true, true, true, Token));
        Assert.Null(handler.Uri);
        using var finalHandler = new Handler("""{"done":true,"done_reason":"stop","message":{"role":"assistant","content":"{}"}}""");
        var final = await new OllamaEngineerRoundTransport(finalHandler).SendAsync(Model, history, true, true, false, Token);
        Assert.Equal("{}", final.Answer);
        using var body = JsonDocument.Parse(finalHandler.Body!);
        Assert.False(body.RootElement.TryGetProperty("tools", out _));
        history[4] = new("assistant", "", Call);
        await Assert.ThrowsAsync<DomainException>(() =>
            new OllamaEngineerRoundTransport(handler).SendAsync(Model, history, true, true, false, Token));
        Assert.Null(handler.Uri);
    }

    private sealed class Handler(string body, string contentType = "application/x-ndjson",
        HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) };
        }
    }
}
