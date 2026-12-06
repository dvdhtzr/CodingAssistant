using System.Text;
using System.Text.Json;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Observatory;

public static partial class CaptureSanitizer
{
    private const string QualifiedRequestProjection = "QualifiedRequestFields";
    private const string QualifiedResponseProjection = "QualifiedCompletedRoundFields";

    private sealed record QualifiedMessage(string Role, string Content, string? ToolName, JsonElement? Call, string? Argument);

    /// <summary>Project actual prepared fields. Schemas are represented by their observed function names;
    /// raw provider envelopes, unknown fields and private reasoning are never retained.</summary>
    public static SanitizedCapture? QualifiedRequest(ProjectId project, QualifiedRoundContent round,
        CaptureClassification classification, IReadOnlyList<string> secrets)
    {
        if (!HexId.IsValid(project.Value) || !QualifiedBounds(round) ||
            classification is not (CaptureClassification.ProviderRequest or CaptureClassification.Instructions or CaptureClassification.Context))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(round.RequestBody, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (!UniqueFields(root) || !Fields(root, "model", "messages", "stream", "think", "format", "options", "tools") ||
                !TryString(root, "model", out var model) || !ModelName.IsValidLocal(model) ||
                !root.TryGetProperty("stream", out var stream) || stream.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                stream.GetBoolean() != round.Streaming || !root.TryGetProperty("think", out var think) || think.ValueKind != JsonValueKind.False ||
                !root.TryGetProperty("options", out var options) || !QualifiedOptions(options) ||
                !root.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array ||
                messages.GetArrayLength() is < 1 or > 35)
            {
                return null;
            }

            var parts = new List<QualifiedMessage>();
            foreach (var row in messages.EnumerateArray())
            {
                if (!TryQualifiedMessage(row, out var message))
                {
                    return null;
                }

                parts.Add(message!);
            }

            if (parts[0].Role != "system" || parts.Skip(1).Any(p => p.Role == "system") || !QualifiedHistory(parts))
            {
                return null;
            }

            var names = new List<string>();
            if (root.TryGetProperty("tools", out var tools))
            {
                if (tools.ValueKind != JsonValueKind.Array || tools.GetArrayLength() != 3)
                {
                    return null;
                }

                foreach (var definition in tools.EnumerateArray())
                {
                    if (!TryString(definition, "type", out var type) || type != "function" ||
                        !definition.TryGetProperty("function", out var function) || !TryString(function, "name", out var name) ||
                        NativeArgumentName(name) is null || names.Contains(name, StringComparer.Ordinal))
                    {
                        return null;
                    }

                    names.Add(name);
                }
            }

            var format = root.TryGetProperty("format", out var selectedFormat);
            if (format && (selectedFormat.ValueKind != JsonValueKind.String || selectedFormat.GetString() != "json" ||
                !round.Streaming || names.Count != 0 || parts.Any(p => p.Call is not null || p.Role == "tool")))
            {
                return null;
            }

            // Scan all actual bodies and arguments together for known values before per-message
            // omission. Unknown secret heuristics are reapplied over all surviving free text.
            var texts = parts.Select(p => p.Argument ?? p.Content).ToArray();
            var knownSafe = ValidSecrets(secrets) && KnownValuesSafe(round.RequestBody, secrets) &&
                KnownValuesSafe(model + string.Concat(texts), secrets);
            var safe = texts.Select(text => knownSafe && SafeAssembly([text], secrets)).ToArray();
            var retained = texts.Where((_, index) => safe[index]).ToArray();
            var safeTogether = retained.Length != 0 && SafeAssembly(retained, secrets) &&
                SafeAssembly([model + string.Concat(retained)], secrets);

            if (classification != CaptureClassification.ProviderRequest)
            {
                // Structured call arguments have their own exact consultation capture. Do not flatten
                // a native call into invented assistant text in Detailed history.
                var detailed = parts.Select((part, index) => new
                {
                    index,
                    role = part.Role,
                    content = part.Call is null && safe[index] && safeTogether ? part.Content : null,
                    omitted = part.Call is not null || !safe[index] || !safeTogether,
                }).Where(p => (p.role == "system") == (classification == CaptureClassification.Instructions)).ToArray();
                return detailed.Length == 0 ? null : Encode(new { qualifiedProtocol = true, messages = detailed },
                    detailed.Any(p => p.omitted));
            }

            var projected = parts.Select((part, index) =>
            {
                var row = new Dictionary<string, object> { ["role"] = part.Role };
                if (part.ToolName is not null)
                {
                    row["tool_name"] = part.ToolName;
                }

                if (safe[index] && safeTogether)
                {
                    row["content"] = part.Content;
                    if (part.Call is { } call)
                    {
                        row["tool_calls"] = call;
                    }
                }
                else
                {
                    row["omitted"] = true;
                }

                return row;
            }).ToArray();
            var fields = new Dictionary<string, object>
            {
                ["projection"] = QualifiedRequestProjection,
                ["stream"] = round.Streaming,
                ["think"] = false,
                ["messages"] = projected,
                ["options"] = options,
                ["advertisedTools"] = names,
            };
            if (knownSafe && SafeAssembly([model], secrets))
            {
                fields["model"] = model;
            }

            if (format)
            {
                fields["format"] = "json";
            }

            // Always a selected-field projection, not an original body.
            return Encode(fields, true);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public static SanitizedCapture? QualifiedResponse(ProjectId project, QualifiedRoundContent round, IReadOnlyList<string> secrets)
    {
        if (!HexId.IsValid(project.Value) || !QualifiedBounds(round) || !ValidSecrets(secrets) ||
            round.PromptEvalCount is < 0 || round.EvalCount is < 0 ||
            new[] { round.TotalDuration, round.LoadDuration, round.PromptEvalDuration, round.EvalDuration }
                .Any(value => value is < 0 or > 9_007_199_254_740_991L))
        {
            return null;
        }

        var fields = new Dictionary<string, object?>
        {
            ["projection"] = QualifiedResponseProjection,
            ["streaming"] = round.Streaming,
            ["wireBytes"] = round.WireBytes,
            ["frames"] = round.Frames,
            ["answerCharacters"] = round.AnswerCharacters,
            ["done"] = true,
            ["done_reason"] = "stop",
            ["prompt_eval_count"] = round.PromptEvalCount,
            ["eval_count"] = round.EvalCount,
            ["total_duration"] = round.TotalDuration,
            ["load_duration"] = round.LoadDuration,
            ["prompt_eval_duration"] = round.PromptEvalDuration,
            ["eval_duration"] = round.EvalDuration,
        };
        if (round.Call is { } call)
        {
            fields["nativeCall"] = new
            {
                name = call.Name,
                argumentName = call.ArgumentName,
                argument = SafeAssembly([call.Argument], secrets) ? call.Argument : null,
                providerIndex = call.ProviderIndex,
            };
        }
        else
        {
            // The complete adapter answer, after its existing trimming/thinking handling.
            fields["assembledAnswer"] = SafeAssembly([round.Answer!], secrets) ? round.Answer : null;
        }

        if (!KnownValuesSafe(JsonSerializer.Serialize(fields), secrets))
        {
            return null;
        }

        return Encode(fields, true);
    }

    public static bool QualifiedBounds(QualifiedRoundContent round) =>
        (long)Encoding.UTF8.GetByteCount(round.RequestBody) + Encoding.UTF8.GetByteCount(round.Answer ?? "") +
            Encoding.UTF8.GetByteCount(round.Call?.Argument ?? "") <= 256 * 1024 &&
        round.WireBytes is > 0 and <= 2 * 1024 * 1024 && round.Frames is >= 1 and <= 8192 &&
        (round.Streaming || round.Frames == 1 && round.WireBytes <= 130_000) &&
        round.AnswerCharacters is >= 0 and <= 130_000 &&
        (round.Call is { } call
            ? round.Answer is null && round.AnswerCharacters == 0 && NativeArgumentName(call.Name) is { } argumentName && argumentName == call.ArgumentName &&
                ValidNativeArgument(call.Argument) && call.ProviderIndex is null or 0
            : !string.IsNullOrWhiteSpace(round.Answer) && round.Answer.Length == round.AnswerCharacters &&
                Encoding.UTF8.GetByteCount(round.Answer) <= 130_000);

    private static bool ValidSecrets(IReadOnlyList<string> secrets) =>
        secrets.Count <= MaxKnownSecrets && secrets.All(s => !string.IsNullOrEmpty(s) && s.Length <= MaxSecretChars);

    private static string? NativeArgumentName(string name) => name switch
    {
        "atlas_find_symbols" => "query",
        "atlas_get_relationships" or "atlas_source_excerpt" => "symbolId",
        _ => null,
    };

    private static bool ValidNativeArgument(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 80 && !value.Any(char.IsControl);

    private static bool QualifiedOptions(JsonElement options) =>
        Fields(options, "temperature", "num_predict", "num_ctx") &&
        options.TryGetProperty("temperature", out var temperature) && temperature.TryGetDouble(out var value) && value == 0.2 &&
        options.TryGetProperty("num_predict", out var predict) && predict.TryGetInt32(out var prediction) && prediction == 8000 &&
        options.TryGetProperty("num_ctx", out var context) && context.TryGetInt32(out var length) && length == 16384;

    private static bool TryQualifiedMessage(JsonElement row, out QualifiedMessage? message)
    {
        message = null;
        if (!Fields(row, "role", "content", "tool_name", "tool_calls") ||
            !TryString(row, "role", out var role) || role is not ("system" or "user" or "assistant" or "tool") ||
            !TryString(row, "content", out var content) || content.Length > 18_000)
        {
            return false;
        }

        if (role == "tool")
        {
            if (!TryString(row, "tool_name", out var tool) || NativeArgumentName(tool) is null ||
                row.TryGetProperty("tool_calls", out _) || Encoding.UTF8.GetByteCount(content) > 16 * 1024)
            {
                return false;
            }

            message = new(role, content, tool, null, null);
            return true;
        }

        if (row.TryGetProperty("tool_name", out _))
        {
            return false;
        }

        if (row.TryGetProperty("tool_calls", out var calls))
        {
            if (role != "assistant" || content.Length != 0 || !ReadQualifiedCall(calls, out _, out var argument))
            {
                return false;
            }

            message = new(role, content, null, calls, argument);
            return true;
        }

        message = new(role, content, null, null, null);
        return true;
    }

    private static bool ReadQualifiedCall(JsonElement calls, out string name, out string argument)
    {
        name = argument = "";
        if (calls.ValueKind != JsonValueKind.Array || calls.GetArrayLength() != 1 ||
            Encoding.UTF8.GetByteCount(calls[0].GetRawText()) > 1000 ||
            !Fields(calls[0], "type", "function") || !TryString(calls[0], "type", out var type) || type != "function" ||
            !calls[0].TryGetProperty("function", out var function) || !Fields(function, "name", "arguments", "index") ||
            !TryString(function, "name", out name) || NativeArgumentName(name) is not { } key ||
            !function.TryGetProperty("arguments", out var args) || !Fields(args, key) || !TryString(args, key, out argument) ||
            !ValidNativeArgument(argument) || (function.TryGetProperty("index", out var index) &&
                (!index.TryGetInt32(out var ordinal) || ordinal != 0)))
        {
            return false;
        }

        return true;
    }

    private static bool QualifiedHistory(IReadOnlyList<QualifiedMessage> parts)
    {
        string? pending = null;
        var calls = 0;
        foreach (var part in parts)
        {
            if (pending is not null)
            {
                if (part.Role != "tool" || part.ToolName != pending)
                {
                    return false;
                }

                pending = null;
            }
            else if (part.Call is { } call)
            {
                if (++calls > 2 || !ReadQualifiedCall(call, out var name, out _))
                {
                    return false;
                }

                pending = name;
            }
            else if (part.Role == "tool")
            {
                return false;
            }
        }

        return pending is null;
    }
}
