using System.Text;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Agents.Tests;

public sealed class OllamaBoundedRoundTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Split_utf8_and_ndjson_preserve_complete_answer_and_actual_terminal_metrics()
    {
        var first = Frame(false, "{\"name\":\"caf");
        var second = Frame(false, "é\"}").Replace("\\u00E9", "é", StringComparison.Ordinal);
        var terminal = """{"done":true,"done_reason":"stop","prompt_eval_count":12,"eval_count":7,"eval_duration":3000,"message":{"role":"assistant","content":""}}""";
        var wire = first + "\r\n" + second + "\n" + terminal + "\n";
        await using var stream = new FragmentedStream(Encoding.UTF8.GetBytes(wire), 1);
        var result = await OllamaBoundedRoundReader.ReadAsync(stream, true, false, Token);
        Assert.Equal("{\"name\":\"café\"}", result.Answer);
        Assert.Null(result.ToolCall);
        Assert.Equal(3, result.Frames);
        Assert.Equal(Encoding.UTF8.GetByteCount(wire), result.WireBytes);
        Assert.Equal(15, result.AnswerCharacters);
        Assert.Equal(12, result.Completion.PromptEvalCount);
        Assert.Equal(7, result.Completion.EvalCount);
        Assert.Equal(3000L, result.Completion.EvalDuration);
        Assert.Null(result.Completion.LoadDuration);
    }

    [Theory]
    [InlineData("atlas_find_symbols", "query")]
    [InlineData("atlas_get_relationships", "symbolId")]
    [InlineData("atlas_source_excerpt", "symbolId")]
    public async Task Complete_native_call_is_typed_not_a_final_answer(string name, string argument)
    {
        var wire = Call(name, argument, "fixture", false) + "\n" + Frame(true, "");
        var result = await Read(wire, nativeAllowed: true);
        Assert.Null(result.Answer);
        Assert.Equal(new OllamaNativeCall(name, argument, "fixture", 0), result.ToolCall);
        Assert.Equal("stop", result.Completion.DoneReason);
        Assert.Null(result.Completion.EvalCount);
        var nonstreamed = await Read(Call(name, argument, "fixture", true), nativeAllowed: true, streaming: false);
        Assert.Equal(result.ToolCall, nonstreamed.ToolCall);
    }

    [Theory]
    [InlineData("""{"done":false,"message":{"role":"assistant","content":"partial"}}""")]
    [InlineData("""{"done":true,"done_reason":"unknown","message":{"role":"assistant","content":"answer"}}""")]
    [InlineData("""{"done":true,"message":{"role":"assistant","content":"answer"}}""")]
    [InlineData("""{"done":true,"done":false,"done_reason":"stop","message":{"role":"assistant","content":"answer"}}""")]
    [InlineData("""{"done":true,"done_reason":"stop","message":{"role":"user","content":"answer"}}""")]
    [InlineData("""{"done":true,"done_reason":"stop","message":{"role":"assistant","content":"answer","images":["unsafe"]}}""")]
    [InlineData("""{"error":"private failure","done":true}""")]
    [InlineData("not-json")]
    public async Task Incomplete_or_invalid_round_is_rejected(string wire)
    {
        await Reject(wire);
    }

    [Fact]
    public async Task Truncation_is_distinct_and_thinking_only_is_never_an_answer()
    {
        var truncated = """{"done":true,"done_reason":"length","message":{"role":"assistant","content":"partial"}}""";
        Assert.Equal(ErrorCode.ModelOutputTruncated,
            (await Assert.ThrowsAsync<DomainException>(() => Read(truncated))).Error);
        var thinking = """{"done":true,"done_reason":"stop","message":{"role":"assistant","content":"","thinking":"private"}}""";
        Assert.Equal(ErrorCode.ModelThinkingOnly,
            (await Assert.ThrowsAsync<DomainException>(() => Read(thinking))).Error);
    }

    [Fact]
    public async Task Duplicate_terminal_trailing_frame_and_unadmitted_native_call_are_denied()
    {
        var terminal = Frame(true, "answer");
        await Reject(terminal + "\n" + terminal);
        await Reject(terminal + "\n" + Frame(false, "late"));
        await Reject(Call("atlas_find_symbols", "query", "fixture", true), false);
    }

    [Fact]
    public async Task Ollama_provider_id_field_is_accepted_but_not_required()
    {
        // Real Ollama 0.40.18 shape: tool_calls[0] carries {"id":"call_...","function":{...}}.
        var withId = """{"done":false,"message":{"role":"assistant","content":"","tool_calls":[{"id":"call_abc123","function":{"index":0,"name":"atlas_find_symbols","arguments":{"query":"util"}}}]}}""" +
            "\n" + Frame(true, "");
        var r = await Read(withId, nativeAllowed: true);
        Assert.Null(r.Answer);
        Assert.NotNull(r.ToolCall);
        Assert.Equal("atlas_find_symbols", r.ToolCall!.Name);
        Assert.Equal("util", r.ToolCall.Argument);

        // Bare function-object (no id, no type) also accepted so our own echo serialization is valid input.
        var bare = """{"done":false,"message":{"role":"assistant","content":"","tool_calls":[{"function":{"index":0,"name":"atlas_find_symbols","arguments":{"query":"util"}}}]}}""" +
            "\n" + Frame(true, "");
        Assert.NotNull((await Read(bare, nativeAllowed: true)).ToolCall);

        // Malformed id is still rejected: empty, non-string, non-ASCII, too long, or unknown sibling fields.
        await Reject("""{"done":true,"done_reason":"stop","message":{"role":"assistant","content":"","tool_calls":[{"id":"","function":{"name":"atlas_find_symbols","arguments":{"query":"a"}}}]}}""", true);
        await Reject("""{"done":true,"done_reason":"stop","message":{"role":"assistant","content":"","tool_calls":[{"id":123,"function":{"name":"atlas_find_symbols","arguments":{"query":"a"}}}]}}""", true);
        await Reject("""{"done":true,"done_reason":"stop","message":{"role":"assistant","content":"","tool_calls":[{"id":"call with space","function":{"name":"atlas_find_symbols","arguments":{"query":"a"}}}]}}""", true);
        await Reject("""{"done":true,"done_reason":"stop","message":{"role":"assistant","content":"","tool_calls":[{"id":"call_1","role":"assistant","function":{"name":"atlas_find_symbols","arguments":{"query":"a"}}}]}}""", true);
        var longId = new string('a', 65);
        await Reject("{\"done\":true,\"done_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"\",\"tool_calls\":[{\"id\":\"" +
            longId + "\",\"function\":{\"name\":\"atlas_find_symbols\",\"arguments\":{\"query\":\"a\"}}}]}}", true);
    }

    [Fact]
    public async Task Native_dialect_rejects_duplicates_multiple_calls_mixed_content_and_bad_arguments()
    {
        var call = Call("atlas_find_symbols", "query", "fixture", false);
        await Reject(call + "\n" + call + "\n" + Frame(true, ""), true);
        await Reject(Frame(false, "candidate") + "\n" + call + "\n" + Frame(true, ""), true);
        await Reject(Call("shell", "query", "fixture", true), true);
        await Reject(Call("atlas_find_symbols", "path", "fixture", true), true);
        await Reject(Call("atlas_find_symbols", "query", new string('a', 81), true), true);
        await Reject(Call("atlas_find_symbols", "query", "a\nb", true), true);
        await Reject("""{"done":true,"done_reason":"stop","message":{"role":"assistant","tool_calls":[{"function":{"name":"atlas_find_symbols","arguments":{"query":"a","query":"b"}}}]}}""", true);
        await Reject("""{"done":true,"done_reason":"stop","message":{"role":"assistant","tool_calls":[{"function":{"name":"atlas_find_symbols","arguments":{"query":"a"}}},{"function":{"name":"atlas_find_symbols","arguments":{"query":"b"}}}]}}""", true);
    }

    [Fact]
    public async Task Wire_frame_answer_and_frame_count_limits_reject_without_completion()
    {
        await Reject(new string('x', OllamaBoundedRoundReader.MaximumFrameBytes + 1));
        var piece = Frame(false, new string('x', 50_000));
        await Reject(piece + "\n" + piece + "\n" + piece + "\n" + Frame(true, ""));
        var empty = Frame(false, "") + "\n";
        await Reject(string.Concat(Enumerable.Repeat(empty, OllamaBoundedRoundReader.MaximumFrames + 1)));
        var large = Frame(false, "") + new string(' ', 60_000) + "\n";
        await Reject(string.Concat(Enumerable.Repeat(large, 36)) + Frame(true, "answer"));
    }

    [Fact]
    public async Task Invalid_utf8_and_cancelled_read_are_not_usable_rounds()
    {
        await using var invalid = new FragmentedStream([0xc3, 0x28, 0x0a], 1);
        Assert.Equal(ErrorCode.ModelOutputRejected,
            (await Assert.ThrowsAsync<DomainException>(() =>
                OllamaBoundedRoundReader.ReadAsync(invalid, true, false, Token))).Error);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await using var input = new MemoryStream(Encoding.UTF8.GetBytes(Frame(true, "answer")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            OllamaBoundedRoundReader.ReadAsync(input, true, false, cancellation.Token));
    }

    [Fact]
    public async Task Mid_body_cancellation_never_returns_a_partial_round()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await using var stream = new WaitingStream(Encoding.UTF8.GetBytes(Frame(false, "partial") + "\n"));
        var read = OllamaBoundedRoundReader.ReadAsync(stream, true, false, cancellation.Token);
        await stream.Waiting.Task.WaitAsync(TestLimits.Stuck, Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
    }

    [Fact]
    public async Task Actual_read_progress_is_visible_before_completion_without_partial_text()
    {
        var clock = new ProgressClock();
        var snapshots = new LiveInferenceSnapshots(clock);
        var project = ProjectId.New();
        using var observed = snapshots.Begin(new LiveRoundIdentity(project, HexId.New(), HexId.New(), HexId.New(),
            "notes-page", 1, true))!;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        const string secret = "private-canary";
        var payload = Encoding.UTF8.GetBytes(Frame(false, secret) + "\n");
        await using var stream = new WaitingStream(payload);
        var read = OllamaBoundedRoundReader.ReadAsync(stream, true, false, cancellation.Token, observed);
        await stream.Waiting.Task.WaitAsync(TestLimits.Stuck, Token);
        clock.Advance();
        var mid = Assert.Single(snapshots.Read(project));
        Assert.False(read.IsCompleted);
        Assert.Equal("Receiving", mid.State);
        Assert.Equal(payload.Length, mid.WireBytes);
        Assert.Equal(1, mid.Frames);
        Assert.Equal(secret.Length, mid.ContentCharacters);
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(mid), StringComparison.Ordinal);
        Assert.Empty(snapshots.Read(ProjectId.New()));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        observed.Finish(LiveRoundState.Cancelled);
        Assert.Equal("Cancelled", Assert.Single(snapshots.Read(project)).State);
    }

    private sealed class ProgressClock : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _timestamp;

        internal void Advance() => _timestamp += 100;
    }

    private sealed class WaitingStream(byte[] bytes) : MemoryStream(bytes)
    {
        internal TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await base.ReadAsync(buffer, cancellationToken);
            if (count != 0)
            {
                return count;
            }

            Waiting.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private static string Frame(bool done, string content) => done
        ? JsonSerializer.Serialize(new { done, done_reason = "stop", message = new { role = "assistant", content } })
        : JsonSerializer.Serialize(new { done, message = new { role = "assistant", content } });

    private static string Call(string name, string key, string value, bool done)
    {
        var tool = new { function = new { name, index = 0, arguments = new Dictionary<string, string> { [key] = value } } };
        var message = new { role = "assistant", content = "", tool_calls = new[] { tool } };
        return done ? JsonSerializer.Serialize(new { done, done_reason = "stop", message })
            : JsonSerializer.Serialize(new { done, message });
    }

    private static async Task<OllamaRoundResult> Read(string wire, bool nativeAllowed = false, bool streaming = true)
    {
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(wire));
        return await OllamaBoundedRoundReader.ReadAsync(stream, streaming, nativeAllowed, Token);
    }

    private static async Task Reject(string wire, bool nativeAllowed = false) =>
        Assert.Equal(ErrorCode.ModelOutputRejected,
            (await Assert.ThrowsAsync<DomainException>(() => Read(wire, nativeAllowed))).Error);

    private sealed class FragmentedStream(byte[] bytes, int fragment) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(fragment, buffer.Length)], cancellationToken);
    }
}
