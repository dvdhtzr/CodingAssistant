using System.Net;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Agents.Review;
using CodingAssistant.Application.Agents;
using CodingAssistant.Domain;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Agents.Tests;

public sealed class OllamaResponseTests
{
    private static string Payload(string content, string doneReason = "stop", string? thinking = null) =>
        JsonSerializer.Serialize(new { done_reason = doneReason, message = new { content, thinking } });

    [Fact]
    public void Truncated_long_form_output_is_rejected_not_saved_partially()
    {
        var error = Assert.Throws<DomainException>(() =>
            OllamaResponse.ReadAssistantContent(Payload("# Half a spec", "length"), AgentPurpose.Specification));

        Assert.Equal(ErrorCode.ModelOutputTruncated, error.Error);
    }

    [Fact]
    public void Truncated_behavioral_verdict_is_rejected_even_if_json_is_complete()
    {
        const string json = """{"verdict":"Addressed","rationale":"The assertion covers the exact criterion."}""";
        Assert.Equal(ErrorCode.ModelOutputTruncated, Assert.Throws<DomainException>(() =>
            OllamaResponse.ReadAssistantContent(Payload(json, "length"), AgentPurpose.BehavioralContractReview)).Error);
    }

    [Fact]
    public void Thinking_without_an_answer_is_reported_as_thinking_only()
    {
        var error = Assert.Throws<DomainException>(() =>
            OllamaResponse.ReadAssistantContent(Payload("", thinking: "hmm"), AgentPurpose.Interview));

        Assert.Equal(ErrorCode.ModelThinkingOnly, error.Error);
    }

    [Theory]
    [InlineData("<think>plan</think>\n# Spec", "# Spec")]
    [InlineData("reasoning</think># Spec", "# Spec")]
    [InlineData("# Spec without tags", "# Spec without tags")]
    public void Closed_leading_reasoning_is_removed_from_specifications(string content, string expected) =>
        Assert.Equal(expected, OllamaResponse.ReadAssistantContent(Payload(content), AgentPurpose.Specification));

    [Theory]
    [InlineData("<think>never closed")]
    [InlineData("# Spec <think>inner</think>")]
    [InlineData("<think>a</think><think>b</think>answer")]
    public void Unsafe_reasoning_markup_is_rejected(string content) =>
        Assert.Equal(ErrorCode.ModelThinkingOnly, Assert.Throws<DomainException>(() =>
            OllamaResponse.ReadAssistantContent(Payload(content), AgentPurpose.Specification)).Error);

    [Fact]
    public void Json_engineering_answers_keep_literal_think_markup()
    {
        const string json = """{"source":"<think>x</think>"}""";

        Assert.Equal(json, OllamaResponse.ReadAssistantContent(Payload(json), AgentPurpose.SoftwareEngineer));
    }
}

public sealed class OllamaChatClientTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static (OllamaChatClient Client, RecordingHandler Handler) Client(AgentPurpose purpose,
        HttpStatusCode status = HttpStatusCode.OK, string content = "{\"message\":\"Hi there, a question?\",\"readyForSpecification\":false}")
    {
        var handler = new RecordingHandler(status, JsonSerializer.Serialize(new { message = new { content } }));
        return (new OllamaChatClient("qwen2.5-coder:14b", purpose, NullLogger<OllamaChatClient>.Instance, handler), handler);
    }

    [Fact]
    public async Task Request_goes_to_loopback_with_thinking_off_and_the_interview_schema()
    {
        var (client, handler) = Client(AgentPurpose.Interview);

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "objective")],
            new ChatOptions { Instructions = "SYSTEM POLICY" }, Token);

        Assert.Equal(new Uri("http://127.0.0.1:11434/api/chat"), handler.Uri);
        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        Assert.False(root.GetProperty("think").GetBoolean());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal("object", root.GetProperty("format").GetProperty("type").GetString());
        Assert.Equal(750, root.GetProperty("options").GetProperty("num_predict").GetInt32());
        var first = root.GetProperty("messages")[0];
        Assert.Equal(("system", "SYSTEM POLICY"), (first.GetProperty("role").GetString(), first.GetProperty("content").GetString()));
    }

    [Fact]
    public async Task Behavioral_review_and_file_QA_use_distinct_exact_schemas()
    {
        const string answer = """{"verdict":"Addressed","rationale":"The assertion covers the exact criterion."}""";
        var (client, handler) = Client(AgentPurpose.BehavioralContractReview, content: answer);
        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "criterion and evaluator")],
            new ChatOptions { Instructions = "SYSTEM POLICY" }, Token);
        Assert.Equal(answer, response.Text);
        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        var schema = root.GetProperty("format");
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "verdict", "rationale" }, schema.GetProperty("required").EnumerateArray().Select(v => v.GetString()));
        var properties = schema.GetProperty("properties");
        Assert.Equal(new[] { "Addressed", "NotAddressed", "UnableToDetermine" },
            properties.GetProperty("verdict").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(12, properties.GetProperty("rationale").GetProperty("minLength").GetInt32());
        Assert.Equal(500, properties.GetProperty("rationale").GetProperty("maxLength").GetInt32());
        Assert.Equal(0.0, root.GetProperty("options").GetProperty("temperature").GetDouble());
        Assert.Equal(768, root.GetProperty("options").GetProperty("num_predict").GetInt32());
        Assert.False(root.GetProperty("think").GetBoolean());

        var (qa, qaHandler) = Client(AgentPurpose.QaEngineer);
        await qa.GetResponseAsync([new ChatMessage(ChatRole.User, "source")], Asking("QA", ReviewSchemas.Qa(["notes-page:1", "notes-page:2"])), Token);
        using var qaBody = JsonDocument.Parse(qaHandler.Body!);
        var qaSchema = qaBody.RootElement.GetProperty("format");
        Assert.Equal("object", qaSchema.GetProperty("type").GetString());
        Assert.False(qaSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "summary", "findings", "manualChecks", "implementationEvidence", "crossFileObservations" },
            qaSchema.GetProperty("required").EnumerateArray().Select(v => v.GetString()));
        var qaProperties = qaSchema.GetProperty("properties");
        Assert.Equal(1, qaProperties.GetProperty("manualChecks").GetProperty("minItems").GetInt32());
        Assert.Equal(6, qaProperties.GetProperty("findings").GetProperty("maxItems").GetInt32());
        Assert.Equal(4, qaProperties.GetProperty("implementationEvidence").GetProperty("maxItems").GetInt32());
        Assert.Equal(3, qaProperties.GetProperty("crossFileObservations").GetProperty("maxItems").GetInt32());
        var finding = qaProperties.GetProperty("findings").GetProperty("items");
        Assert.False(finding.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "Critical", "Major", "Minor" },
            finding.GetProperty("properties").GetProperty("severity").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(3500, qaBody.RootElement.GetProperty("options").GetProperty("num_predict").GetInt32());
        Assert.Equal(16384, qaBody.RootElement.GetProperty("options").GetProperty("num_ctx").GetInt32());

        // Only criteria of the approved plan can be named. A finding may name none.
        Assert.Equal(["notes-page:1", "notes-page:2", null], Criteria(finding));
        Assert.Equal(["notes-page:1", "notes-page:2"], Criteria(qaProperties.GetProperty("implementationEvidence").GetProperty("items")));
        Assert.Equal(["notes-page:1", "notes-page:2"], Criteria(qaProperties.GetProperty("crossFileObservations").GetProperty("items")));

        static string?[] Criteria(JsonElement item) => [.. item.GetProperty("properties").GetProperty("criterionId")
            .GetProperty("enum").EnumerateArray().Select(v => v.GetString())];
    }

    private static ChatOptions Asking(string policy, JsonElement schema) =>
        new() { Instructions = policy, ResponseFormat = ChatResponseFormat.ForJsonSchema(schema) };

    [Fact]
    public async Task Tools_are_refused()
    {
        var (client, handler) = Client(AgentPurpose.Interview);
        var options = new ChatOptions { Instructions = "x", Tools = [AIFunctionFactory.Create(() => 1, "tool")] };

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            client.GetResponseAsync([new ChatMessage(ChatRole.User, "u")], options, Token));

        Assert.Equal(ErrorCode.InvalidInput, error.Error);
        Assert.Null(handler.Uri);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "MODEL_NOT_INSTALLED")]
    [InlineData(HttpStatusCode.InternalServerError, "LOCAL_MODEL_UNAVAILABLE")]
    public async Task Server_errors_map_to_error_codes(HttpStatusCode status, string code)
    {
        var (client, _) = Client(AgentPurpose.Interview, status);

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            client.GetResponseAsync([new ChatMessage(ChatRole.User, "u")], new ChatOptions { Instructions = "x" }, Token));

        Assert.Equal(code, error.Error.Code);
    }

    [Theory]
    [InlineData("""{"error":"prediction aborted, token repeat limit reached"}""", "MODEL_OUTPUT_ABORTED")]
    [InlineData("""{"error":"model runner has unexpectedly stopped"}""", "LOCAL_MODEL_UNAVAILABLE")]
    [InlineData("""{"error":"other: prediction aborted, token repeat limit reached"}""", "LOCAL_MODEL_UNAVAILABLE")]
    [InlineData("""{"error":"model requires more system memory (24.0 GiB) than is available (11.7 GiB)"}""", "LOCAL_MODEL_NOT_LOADED")]
    [InlineData("""{"error":"unable to load model: /root/.ollama/models/blobs/sha256-abc"}""", "LOCAL_MODEL_NOT_LOADED")]
    [InlineData("""{"error":"llama runner process has terminated: exit status 2"}""", "LOCAL_MODEL_NOT_LOADED")]
    [InlineData("""{"error":"error loading model: unable to allocate CUDA0 buffer"}""", "LOCAL_MODEL_NOT_LOADED")]
    [InlineData("""{"error":"llama-server process no longer running: exit status 0xc0000409: The system detected an overrun of a stack-based buffer in this application. CUDA error: shared object initialization failed\nCUDA error"}""", "LOCAL_MODEL_NOT_LOADED")]
    [InlineData("""{"error":"CUDA error: shared object initialization failed"}""", "LOCAL_MODEL_NOT_LOADED")]
    [InlineData("""{"error":500}""", "LOCAL_MODEL_UNAVAILABLE")]
    [InlineData("not json", "LOCAL_MODEL_UNAVAILABLE")]
    [InlineData("", "LOCAL_MODEL_UNAVAILABLE")]
    public async Task Each_refusal_text_maps_to_its_own_saved_reason(string body, string code)
    {
        using var handler = new RecordingHandler(HttpStatusCode.InternalServerError, body);
        using var client = new OllamaChatClient("qwen3.5:9b", AgentPurpose.LeadSoftwareEngineer,
            NullLogger<OllamaChatClient>.Instance, handler);

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            client.GetResponseAsync([new ChatMessage(ChatRole.User, "u")], new ChatOptions { Instructions = "x" }, Token));

        Assert.Equal(code, error.Error.Code);
        Assert.Equal(code, OperationalDecision.SafeCode(error.Error));
    }

    [Fact]
    public async Task Ollama_error_text_is_logged_on_one_line_within_300_characters()
    {
        var text = "runner stopped\r\nforged line " + new string('x', 400);
        using var handler = new RecordingHandler(HttpStatusCode.InternalServerError, "{\"error\":" + JsonSerializer.Serialize(text) + "}");
        var logger = new RecordingLogger<OllamaChatClient>();
        using var client = new OllamaChatClient("qwen3.5:9b", AgentPurpose.LeadSoftwareEngineer, logger, handler);

        await Assert.ThrowsAsync<DomainException>(() =>
            client.GetResponseAsync([new ChatMessage(ChatRole.User, "u")], new ChatOptions { Instructions = "x" }, Token));

        var line = Assert.Single(logger.Lines);
        Assert.Contains("HTTP 500: runner stopped  forged line xxx", line, StringComparison.Ordinal);
        Assert.EndsWith("result=LOCAL_MODEL_UNAVAILABLE", line, StringComparison.Ordinal);
        Assert.DoesNotContain(line, char.IsControl);
        Assert.Equal(300 - "runner stopped  forged line ".Length, line.Count(c => c == 'x'));
    }

    [Fact]
    public async Task Lead_review_asks_for_the_exact_contract_schema()
    {
        var (client, handler) = Client(AgentPurpose.LeadSoftwareEngineer);
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "source")], Asking("Lead", ReviewSchemas.Lead), Token);
        using var body = JsonDocument.Parse(handler.Body!);
        var schema = body.RootElement.GetProperty("format");
        Assert.Equal(JsonValueKind.Object, schema.ValueKind);
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["disposition", "summary", "findings"], Strings(schema.GetProperty("required")));
        var properties = schema.GetProperty("properties");
        Assert.Equal(["Approved", "ApprovedWithRecommendations", "ChangesRequested", "ClarificationRequested", "InsufficientEvidence"],
            Strings(properties.GetProperty("disposition").GetProperty("enum")));
        Assert.Equal((12, 1600), Bounds(properties.GetProperty("summary")));
        Assert.Equal(6, properties.GetProperty("findings").GetProperty("maxItems").GetInt32());
        var finding = properties.GetProperty("findings").GetProperty("items");
        Assert.False(finding.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["severity", "category", "path", "line", "evidence", "impact", "resolution", "verification"],
            Strings(finding.GetProperty("required")));
        var fields = finding.GetProperty("properties");
        Assert.Equal(["Critical", "Major", "Minor", "Advisory"], Strings(fields.GetProperty("severity").GetProperty("enum")));
        Assert.Equal(["Architecture", "Security", "Correctness", "Maintainability", "Performance", "Testability"],
            Strings(fields.GetProperty("category").GetProperty("enum")));
        Assert.Equal("integer", fields.GetProperty("line").GetProperty("type").GetString());
        Assert.Equal((1, 500), Bounds(fields.GetProperty("evidence")));
        Assert.All(new[] { "impact", "resolution", "verification" }, name => Assert.Equal((8, 500), Bounds(fields.GetProperty(name))));

        static string[] Strings(JsonElement values) => [.. values.EnumerateArray().Select(v => v.GetString()!)];
        static (int, int) Bounds(JsonElement text) =>
            (text.GetProperty("minLength").GetInt32(), text.GetProperty("maxLength").GetInt32());
    }

    [Fact]
    public async Task Conversations_without_a_system_message_or_over_the_size_limit_are_refused()
    {
        var (client, _) = Client(AgentPurpose.Interview);

        await Assert.ThrowsAsync<DomainException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "u")], null, Token));
        await Assert.ThrowsAsync<DomainException>(() => client.GetResponseAsync(
            [.. Enumerable.Range(0, 36).Select(_ => new ChatMessage(ChatRole.User, "u"))], new ChatOptions { Instructions = "x" }, Token));
    }

    internal sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }

    internal sealed class RecordingHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }
}
