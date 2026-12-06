using System.Text;
using System.Text.Json;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Observatory;

namespace CodingAssistant.Application.Observatory;

public static partial class CaptureSanitizer
{
    private static bool ReadbackQualifiedRequest(JsonElement root, CaptureIdentity identity, IReadOnlyList<string> secrets)
    {
        if (!identity.Redacted || !Fields(root, "projection", "model", "stream", "think", "format", "messages", "options", "advertisedTools") ||
            !TryString(root, "projection", out var projection) || projection != QualifiedRequestProjection ||
            !root.TryGetProperty("stream", out var stream) || stream.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !root.TryGetProperty("think", out var think) || think.ValueKind != JsonValueKind.False ||
            !root.TryGetProperty("options", out var options) || !QualifiedOptions(options) ||
            !root.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array ||
            messages.GetArrayLength() is < 1 or > 35 ||
            !root.TryGetProperty("advertisedTools", out var tools) || tools.ValueKind != JsonValueKind.Array ||
            tools.GetArrayLength() is not (0 or 3))
        {
            return false;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in tools.EnumerateArray())
        {
            if (tool.ValueKind != JsonValueKind.String || NativeArgumentName(tool.GetString()!) is null || !names.Add(tool.GetString()!))
            {
                return false;
            }
        }

        var hasFormat = root.TryGetProperty("format", out var format);
        if (hasFormat && (format.ValueKind != JsonValueKind.String || format.GetString() != "json" || names.Count != 0 || !stream.GetBoolean()))
        {
            return false;
        }

        var model = "";
        if (root.TryGetProperty("model", out var modelField))
        {
            if (modelField.ValueKind != JsonValueKind.String || !ModelName.IsValidLocal(modelField.GetString()!))
            {
                return false;
            }

            model = modelField.GetString()!;
        }

        var texts = new List<string>();
        var index = 0;
        var calls = 0;
        var toolResults = 0;
        string? pending = null;
        bool previousOmittedAssistant = false;
        foreach (var row in messages.EnumerateArray())
        {
            if (!Fields(row, "role", "content", "tool_name", "tool_calls", "omitted") ||
                !TryString(row, "role", out var role) || role is not ("system" or "user" or "assistant" or "tool") ||
                (role == "system") != (index++ == 0))
            {
                return false;
            }

            if (pending is not null && role != "tool")
            {
                return false;
            }

            if (role == "tool")
            {
                if (hasFormat || ++toolResults > 2 || !TryString(row, "tool_name", out var toolName) ||
                    NativeArgumentName(toolName) is null || (pending is null && !previousOmittedAssistant) ||
                    (pending is not null && toolName != pending))
                {
                    return false;
                }

                pending = null;
            }
            else if (row.TryGetProperty("tool_name", out _))
            {
                return false;
            }

            previousOmittedAssistant = false;
            if (row.TryGetProperty("omitted", out var omitted))
            {
                if (omitted.ValueKind != JsonValueKind.True || row.TryGetProperty("content", out _) ||
                    row.TryGetProperty("tool_calls", out _))
                {
                    return false;
                }

                previousOmittedAssistant = role == "assistant";
                continue;
            }

            if (!TryString(row, "content", out var content) || content.Length > 18_000 ||
                (role == "tool" && Encoding.UTF8.GetByteCount(content) > 16 * 1024))
            {
                return false;
            }

            if (row.TryGetProperty("tool_calls", out var native))
            {
                if (hasFormat || role != "assistant" || content.Length != 0 || ++calls > 2 ||
                    !ReadQualifiedCall(native, out var name, out var argument))
                {
                    return false;
                }

                pending = name;
                texts.Add(argument);
            }
            else
            {
                texts.Add(content);
            }
        }

        return pending is null && (texts.Count == 0 || SafeAssembly(texts, secrets)) &&
            SafeAssembly([model + string.Concat(texts)], secrets);
    }

    private static bool ReadbackQualifiedResponse(JsonElement root, CaptureIdentity identity, IReadOnlyList<string> secrets)
    {
        string[] metrics = ["prompt_eval_count", "eval_count", "total_duration", "load_duration", "prompt_eval_duration", "eval_duration"];
        if (!identity.Redacted || !Fields(root, ["projection", "streaming", "wireBytes", "frames", "answerCharacters",
            "done", "done_reason", "nativeCall", "assembledAnswer", .. metrics]) ||
            !TryString(root, "projection", out var projection) || projection != QualifiedResponseProjection ||
            !root.TryGetProperty("streaming", out var stream) || stream.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !root.TryGetProperty("wireBytes", out var bytes) || !bytes.TryGetInt32(out var wireBytes) || wireBytes is <= 0 or > 2 * 1024 * 1024 ||
            !root.TryGetProperty("frames", out var frames) || !frames.TryGetInt32(out var frameCount) || frameCount is < 1 or > 8192 ||
            (!stream.GetBoolean() && (frameCount != 1 || wireBytes > 130_000)) ||
            !root.TryGetProperty("answerCharacters", out var chars) || !chars.TryGetInt32(out var characters) || characters is < 0 or > 130_000 ||
            !root.TryGetProperty("done", out var done) || done.ValueKind != JsonValueKind.True ||
            !TryString(root, "done_reason", out var reason) || reason != "stop" ||
            !metrics.All(name => root.TryGetProperty(name, out var value) && (value.ValueKind == JsonValueKind.Null ||
                value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n) &&
                n >= 0 && n <= (name.EndsWith("_count", StringComparison.Ordinal) ? int.MaxValue : 9_007_199_254_740_991L))))
        {
            return false;
        }

        var hasAnswer = root.TryGetProperty("assembledAnswer", out var answer);
        if (root.TryGetProperty("nativeCall", out var call))
        {
            return !hasAnswer && characters == 0 && Fields(call, "name", "argumentName", "argument", "providerIndex") &&
                TryString(call, "name", out var name) && NativeArgumentName(name) is { } key &&
                TryString(call, "argumentName", out var argumentName) && argumentName == key &&
                call.TryGetProperty("providerIndex", out var index) &&
                (index.ValueKind == JsonValueKind.Null || index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var i) && i == 0) &&
                call.TryGetProperty("argument", out var argument) && (argument.ValueKind == JsonValueKind.Null ||
                    argument.ValueKind == JsonValueKind.String && ValidNativeArgument(argument.GetString()!) &&
                    SafeAssembly([argument.GetString()!], secrets));
        }

        return hasAnswer && characters > 0 && (answer.ValueKind == JsonValueKind.Null ||
            answer.ValueKind == JsonValueKind.String && answer.GetString()!.Length == characters &&
            Encoding.UTF8.GetByteCount(answer.GetString()!) <= 130_000 && SafeAssembly([answer.GetString()!], secrets));
    }
}
