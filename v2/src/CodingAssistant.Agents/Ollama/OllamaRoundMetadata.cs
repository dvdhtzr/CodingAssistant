using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodingAssistant.Agents.Ollama;

internal sealed record OllamaMessageMetadata(string Role, int Characters);

internal sealed record OllamaRoundMetadata(IReadOnlyList<OllamaMessageMetadata> Messages, int RequestBytes,
    string Outcome, int? HttpStatus, OllamaCompletionMetadata? Completion)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OllamaWireMetadata? Wire { get; init; }
}

internal sealed record OllamaWireMetadata(bool Streaming, int Bytes, int Frames, int AnswerCharacters);

internal sealed record OllamaCompletionMetadata(bool? Done, string? DoneReason, int? PromptEvalCount, int? EvalCount,
    long? TotalDuration, long? LoadDuration, long? PromptEvalDuration, long? EvalDuration)
{
    public static OllamaCompletionMetadata? Read(string? payload)
    {
        if (payload is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            int? Count(string name) => root.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count >= 0 ? count : null;
            long? Duration(string name) => root.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var duration) &&
                duration is >= 0 and <= 9_007_199_254_740_991L ? duration : null;
            bool? done = root.TryGetProperty("done", out var flag) && flag.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? flag.GetBoolean() : null;
            var reason = root.TryGetProperty("done_reason", out var raw) && raw.ValueKind == JsonValueKind.String
                ? SafeReason(raw.GetString()) : null;
            return new OllamaCompletionMetadata(done, reason, Count("prompt_eval_count"), Count("eval_count"),
                Duration("total_duration"), Duration("load_duration"), Duration("prompt_eval_duration"), Duration("eval_duration"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string SafeReason(string? reason) => reason switch
    {
        "stop" => "stop",
        "length" => "length",
        "load" => "load",
        "unload" => "unload",
        _ => "other",
    };
}
