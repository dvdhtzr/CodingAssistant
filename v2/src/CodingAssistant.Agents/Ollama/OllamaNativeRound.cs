using System.Text;
using System.Text.Json;
using CodingAssistant.Domain;

namespace CodingAssistant.Agents.Ollama;

// Internal, transient provider data. Never serialize these records into ordinary activity/logs.
internal sealed record OllamaNativeCall(string Name, string ArgumentName, string Argument, int? ProviderIndex);
internal sealed record OllamaRoundResult(string? Answer, OllamaNativeCall? ToolCall,
    OllamaCompletionMetadata Completion, int WireBytes, int Frames, int AnswerCharacters);

/// <summary>Strict AO3 round assembly; no dispatch, persistence or observer delivery.
/// Initial dialect admits one complete native call object, not speculative field merging.</summary>
internal sealed class OllamaNativeRound(bool nativeAllowed)
{
    internal const int MaximumAnswerBytes = 130_000;
    internal const int MaximumCallBytes = 1000;
    private readonly StringBuilder _answer = new();
    private int _answerBytes;
    private bool _thinking;
    private OllamaNativeCall? _call;
    private OllamaCompletionMetadata? _completion;

    internal bool Done => _completion is not null;

    internal int ContentCharacters => _answer.Length;

    internal void Accept(string payload)
    {
        if (Done)
        {
            throw Rejected();
        }

        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            RequireUniqueProperties(root);
            if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _) ||
                !root.TryGetProperty("done", out var done) ||
                done.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw Rejected();
            }

            if (root.TryGetProperty("message", out var message))
            {
                ReadMessage(message);
            }
            else if (!done.GetBoolean())
            {
                throw Rejected();
            }

            if (!done.GetBoolean())
            {
                if (root.TryGetProperty("done_reason", out _))
                {
                    throw Rejected();
                }

                return;
            }

            var completion = OllamaCompletionMetadata.Read(payload) ?? throw Rejected();
            if (completion.DoneReason == "length")
            {
                throw new DomainException(ErrorCode.ModelOutputTruncated);
            }

            if (completion.DoneReason != "stop")
            {
                throw Rejected();
            }

            _completion = completion;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw Rejected();
        }
    }

    internal OllamaRoundResult Finish(int wireBytes, int frames)
    {
        var completion = _completion ?? throw Rejected();
        var text = _answer.ToString();
        if (_call is not null)
        {
            // Mixed content/tool dialect is not qualified by this initial parser.
            if (!string.IsNullOrWhiteSpace(text))
            {
                throw Rejected();
            }

            return new OllamaRoundResult(null, _call, completion, wireBytes, frames, 0);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new DomainException(_thinking ? ErrorCode.ModelThinkingOnly : ErrorCode.ModelOutputRejected);
        }

        var answer = text.TrimStart().StartsWith('{')
            ? text.Trim()
            : OllamaResponse.StripClosedThinkingPrefix(text);
        return new OllamaRoundResult(answer, null, completion, wireBytes, frames, answer.Length);
    }

    private void ReadMessage(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("role", out var role) || role.ValueKind != JsonValueKind.String ||
            role.GetString() != "assistant")
        {
            throw Rejected();
        }

        foreach (var field in message.EnumerateObject())
        {
            switch (field.Name)
            {
                case "role":
                    break;
                case "content" when field.Value.ValueKind == JsonValueKind.String:
                    var content = field.Value.GetString()!;
                    _answerBytes += Encoding.UTF8.GetByteCount(content);
                    if (_answerBytes > MaximumAnswerBytes)
                    {
                        throw Rejected();
                    }

                    _answer.Append(content);
                    break;
                case "thinking" when field.Value.ValueKind == JsonValueKind.String:
                    _thinking |= !string.IsNullOrWhiteSpace(field.Value.GetString());
                    break;
                case "thinking" or "images" when field.Value.ValueKind == JsonValueKind.Null:
                    break;
                case "tool_calls" when field.Value.ValueKind == JsonValueKind.Array:
                    ReadCalls(field.Value);
                    break;
                default:
                    throw Rejected();
            }
        }
    }

    private void ReadCalls(JsonElement calls)
    {
        if (calls.GetArrayLength() == 0)
        {
            return;
        }

        if (!nativeAllowed || _call is not null || calls.GetArrayLength() != 1)
        {
            throw Rejected();
        }

        var call = calls[0];
        // Ollama 0.40 emits an opaque provider id on every tool_call object. We accept it as bounded
        // ASCII metadata (never echoed on write; the host uses a lease-derived identifier instead).
        if (Encoding.UTF8.GetByteCount(call.GetRawText()) > MaximumCallBytes ||
            call.ValueKind != JsonValueKind.Object ||
            call.EnumerateObject().Any(field => field.Name is not ("type" or "function" or "id")) ||
            (call.TryGetProperty("type", out var type) &&
                (type.ValueKind != JsonValueKind.String || type.GetString() != "function")) ||
            (call.TryGetProperty("id", out var providerId) &&
                (providerId.ValueKind != JsonValueKind.String ||
                    providerId.GetString() is not { Length: > 0 and <= 64 } idValue ||
                    idValue.Any(c => c is not (>= '!' and <= '~')))) ||
            !call.TryGetProperty("function", out var function) ||
            function.ValueKind != JsonValueKind.Object ||
            !function.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
            !function.TryGetProperty("arguments", out var arguments) || arguments.ValueKind != JsonValueKind.Object)
        {
            throw Rejected();
        }

        int? index = null;
        foreach (var field in function.EnumerateObject())
        {
            if (field.Name is "name" or "arguments")
            {
                continue;
            }

            if (field.Name != "index" || field.Value.ValueKind != JsonValueKind.Number || !field.Value.TryGetInt32(out var ordinal) || ordinal != 0)
            {
                throw Rejected();
            }

            index = ordinal;
        }

        var operation = name.GetString()!;
        var key = OllamaNativeToolContract.ArgumentName(operation) ?? throw Rejected();
        if (arguments.EnumerateObject().Count() != 1 || !arguments.TryGetProperty(key, out var argument) ||
            argument.ValueKind != JsonValueKind.String)
        {
            throw Rejected();
        }

        var value = argument.GetString()!;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 80 || value.Any(char.IsControl))
        {
            throw Rejected();
        }

        _call = new OllamaNativeCall(operation, key, value, index);
    }

    private static void RequireUniqueProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    throw Rejected();
                }

                RequireUniqueProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                RequireUniqueProperties(item);
            }
        }
    }

    internal static DomainException Rejected() => new(ErrorCode.ModelOutputRejected);

    // Ollama 0.40 attaches an opaque `id` to every tool_call. We accept it on read as bounded metadata
    // (never echoed on write; the host carries a lease-derived identifier instead). An unbounded or
    // non-ASCII identifier would smuggle untrusted bytes into otherwise-structured capture surfaces.
    private static bool IsBoundedProviderId(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 64 &&
        value.All(c => c is >= '!' and <= '~');
}
