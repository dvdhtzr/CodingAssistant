using System.Text.Json;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Observatory;

public static partial class CaptureSanitizer
{
    /// <summary>Sanitized projection of a complete actual HTTP body, never reconstructed protocol.
    /// Unknown fields are omitted; ambiguous message bodies are omitted together.</summary>
    public static SanitizedCapture? Provider(ProjectId project, ProjectId sourceProject, CaptureClassification classification,
        string payload, IReadOnlyList<string> knownSecrets)
    {
        if (!SameProject(project, sourceProject) || !Bounded(payload) ||
            classification is not (CaptureClassification.ProviderRequest or CaptureClassification.ProviderResponse))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !UniqueFields(root))
            {
                return null;
            }

            var redacted = false;
            var projection = new Dictionary<string, object>();
            if (classification == CaptureClassification.ProviderRequest)
            {
                if (!ProjectRequest(root, projection, knownSecrets, ref redacted))
                {
                    return null;
                }
            }
            else
            {
                ProjectResponse(root, projection, knownSecrets, ref redacted);
            }

            redacted |= root.EnumerateObject().Any(field => !projection.ContainsKey(field.Name));
            return projection.Count == 0 ? null : Encode(projection, redacted);
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            return null;
        }
    }

    private static bool ProjectRequest(JsonElement root, Dictionary<string, object> target,
        IReadOnlyList<string> secrets, ref bool redacted)
    {
        if (!root.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array ||
            messages.GetArrayLength() is < 1 or > 36)
        {
            return false;
        }

        var projected = new List<Dictionary<string, object>>();
        var texts = new List<string>();
        foreach (var message in messages.EnumerateArray())
        {
            if (message.ValueKind != JsonValueKind.Object || !TryString(message, "role", out var role) ||
                role is not ("system" or "user" or "assistant") || !TryString(message, "content", out var content))
            {
                return false;
            }

            projected.Add(new Dictionary<string, object> { ["role"] = role, ["content"] = content });
            texts.Add(content);
            redacted |= message.EnumerateObject().Any(field => field.Name is not ("role" or "content"));
        }

        if (TryString(root, "model", out var model) && ModelName.IsValidLocal(model) && SafeAssembly([model], secrets))
        {
            target["model"] = model;
        }

        // Scan all message bodies together (including the model field) before retaining any body.
        if (!SafeAssembly(texts, secrets) || (target.TryGetValue("model", out var included) &&
            !SafeAssembly([included.ToString()! + string.Concat(texts)], secrets)))
        {
            foreach (var message in projected)
            {
                message.Remove("content");
            }

            target.Remove("model");
            redacted = true;
        }

        target["messages"] = projected;
        CopyBool(root, target, "stream", false);
        CopyBool(root, target, "think", false);
        if (TryString(root, "format", out var format) && format == "json")
        {
            target["format"] = format;
        }

        if (root.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Object)
        {
            var selected = new Dictionary<string, object>();
            foreach (var name in new[] { "num_predict", "num_ctx" })
            {
                CopyInteger(options, selected, name);
            }

            if (options.TryGetProperty("temperature", out var temperature) && temperature.ValueKind == JsonValueKind.Number &&
                temperature.TryGetDouble(out var value) && double.IsFinite(value) && value is >= 0 and <= 2)
            {
                selected["temperature"] = value;
            }

            redacted |= options.EnumerateObject().Any(field => !selected.ContainsKey(field.Name));
            if (selected.Count > 0)
            {
                target["options"] = selected;
            }
        }

        return true;
    }

    private static void ProjectResponse(JsonElement root, Dictionary<string, object> target,
        IReadOnlyList<string> secrets, ref bool redacted)
    {
        CopyBool(root, target, "done");
        if (TryString(root, "done_reason", out var reason) && reason is "stop" or "length" or "load" or "unload")
        {
            target["done_reason"] = reason;
        }

        foreach (var name in new[] { "prompt_eval_count", "eval_count", "total_duration", "load_duration", "prompt_eval_duration", "eval_duration" })
        {
            CopyInteger(root, target, name);
        }

        if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object &&
            TryString(message, "role", out var role) && role == "assistant")
        {
            var selected = new Dictionary<string, object> { ["role"] = role };
            if (TryString(message, "content", out var content) && SafeAssembly([content], secrets))
            {
                selected["content"] = content;
            }

            redacted |= message.EnumerateObject().Any(field => !selected.ContainsKey(field.Name));
            target["message"] = selected;
        }
    }

    private static bool UniqueFields(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() ==
            value.EnumerateObject().Count() && value.EnumerateObject().All(p => UniqueFields(p.Value)),
        JsonValueKind.Array => value.EnumerateArray().All(UniqueFields),
        _ => true,
    };

    private static bool TryString(JsonElement root, string name, out string value)
    {
        value = "";
        if (!root.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = field.GetString() ?? "";
        return true;
    }

    private static void CopyBool(JsonElement root, Dictionary<string, object> target, string name, bool? expected = null)
    {
        if (root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False &&
            (expected is null || value.GetBoolean() == expected))
        {
            target[name] = value.GetBoolean();
        }
    }

    private static void CopyInteger(JsonElement root, Dictionary<string, object> target, string name)
    {
        if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out var number) && number is >= 0 and <= 9_007_199_254_740_991L)
        {
            target[name] = number;
        }
    }
}
