using System.Text;
using System.Text.Json;
using CodingAssistant.Domain.Observatory;

namespace CodingAssistant.Application.Observatory;

public static partial class CaptureSanitizer
{
    /// <summary>Fail-closed second inspection of the authenticated stored projection.
    /// Validate its classified shape and scan free text again with current known secrets.
    /// Structural host labels are not concatenated into synthetic free-text tokens.</summary>
    public static bool SafeReadback(CaptureIdentity identity, JsonElement root, IReadOnlyList<string> secrets)
    {
        try
        {
            if (root.ValueKind != JsonValueKind.Object || !UniqueFields(root) ||
                secrets.Count > MaxKnownSecrets || secrets.Any(s => string.IsNullOrEmpty(s) || s.Length > MaxSecretChars) ||
                !Bounded(root.GetRawText()) || !KnownValuesSafe(root.GetRawText(), secrets))
            {
                return false;
            }

            var decoded = new List<string>();
            CollectReadbackValues(root, decoded);
            if (!KnownValuesSafe(string.Concat(decoded), secrets))
            {
                return false;
            }

            if (root.TryGetProperty("omitted", out var omitted))
            {
                return identity.Redacted && Fields(root, "omitted", "reason") && omitted.ValueKind == JsonValueKind.True &&
                    TryString(root, "reason", out var reason) && reason == "ContentUnavailableOrUnsafe";
            }

            return identity.Classification switch
            {
                CaptureClassification.Instructions or CaptureClassification.Context =>
                    ReadbackDetailed(root, identity, secrets),
                CaptureClassification.Response or CaptureClassification.AtlasArguments =>
                    Fields(root, "segments") && root.TryGetProperty("segments", out var segments) &&
                    segments.ValueKind == JsonValueKind.Array && segments.GetArrayLength() is >= 1 and <= MaxSegments &&
                    segments.EnumerateArray().All(s => s.ValueKind == JsonValueKind.String) &&
                    SafeAssembly(segments.EnumerateArray().Select(s => s.GetString()!).ToArray(), secrets),
                CaptureClassification.AtlasResult => ReadbackAtlas(root, secrets),
                CaptureClassification.ProviderRequest => root.TryGetProperty("projection", out _)
                    ? ReadbackQualifiedRequest(root, identity, secrets) : ReadbackRequest(root, secrets),
                CaptureClassification.ProviderResponse => root.TryGetProperty("projection", out _)
                    ? ReadbackQualifiedResponse(root, identity, secrets) : ReadbackResponse(root, secrets),
                _ => false,
            };
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    private static bool Fields(JsonElement root, params string[] allowed) =>
        root.ValueKind == JsonValueKind.Object && root.EnumerateObject().All(p => allowed.Contains(p.Name, StringComparer.Ordinal));

    private static bool KnownValuesSafe(string value, IReadOnlyList<string> secrets)
    {
        var normalized = value.Normalize(NormalizationForm.FormKC);
        var compact = Compact(normalized);
        return !secrets.Any(secret =>
            normalized.Contains(secret.Normalize(NormalizationForm.FormKC), StringComparison.OrdinalIgnoreCase) ||
            (Compact(secret) is { Length: > 0 } needle && compact.Contains(needle, StringComparison.OrdinalIgnoreCase)));
    }

    private static void CollectReadbackValues(JsonElement value, List<string> decoded)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    CollectReadbackValues(property.Value, decoded);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    CollectReadbackValues(item, decoded);
                }

                break;
            case JsonValueKind.String:
                decoded.Add(value.GetString()!);
                break;
            case JsonValueKind.Number:
                decoded.Add(value.GetRawText());
                break;
        }
    }

    private static bool ReadbackDetailed(JsonElement root, CaptureIdentity identity, IReadOnlyList<string> secrets)
    {
        var qualified = root.TryGetProperty("qualifiedProtocol", out var mode);
        if ((qualified && mode.ValueKind != JsonValueKind.True) ||
            !Fields(root, qualified ? ["messages", "qualifiedProtocol"] : ["messages"]) || !root.TryGetProperty("messages", out var messages) ||
            messages.ValueKind != JsonValueKind.Array || messages.GetArrayLength() is < 1 or > MaxSegments)
        {
            return false;
        }

        var texts = new List<string>();
        var previous = -1;
        foreach (var message in messages.EnumerateArray())
        {
            if (!Fields(message, "index", "role", "content", "omitted") ||
                !message.TryGetProperty("index", out var index) || !index.TryGetInt32(out var ordinal) ||
                ordinal <= previous || ordinal >= MaxSegments ||
                !TryString(message, "role", out var role) || (role is not ("system" or "user" or "assistant") && !(qualified && role == "tool")) ||
                (role == "system") != (identity.Classification == CaptureClassification.Instructions) ||
                !message.TryGetProperty("omitted", out var omitted) || !message.TryGetProperty("content", out var content))
            {
                return false;
            }

            previous = ordinal;
            if (omitted.ValueKind == JsonValueKind.True && identity.Redacted && content.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (omitted.ValueKind != JsonValueKind.False || content.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            texts.Add(content.GetString()!);
        }

        return texts.Count == 0 || SafeAssembly(texts, secrets);
    }

    private static bool ReadbackAtlas(JsonElement root, IReadOnlyList<string> secrets)
    {
        if (!Fields(root, "name", "coverage", "resultCount", "symbols", "relationships", "sourceEvidence") ||
            !TryString(root, "name", out var name) || name is not ("atlas.find_symbols" or "atlas.get_relationships" or "atlas.source_excerpt") ||
            !TryString(root, "coverage", out var coverage) || !KnownAtlasCoverage(coverage) ||
            !root.TryGetProperty("resultCount", out var count) || !count.TryGetInt32(out var number) || number is < 0 or > 16 ||
            !root.TryGetProperty("symbols", out var symbols) || symbols.ValueKind != JsonValueKind.Array ||
            !root.TryGetProperty("relationships", out var relationships) || relationships.ValueKind != JsonValueKind.Array ||
            !root.TryGetProperty("sourceEvidence", out var evidence) || evidence.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null) ||
            symbols.GetArrayLength() + relationships.GetArrayLength() + (evidence.ValueKind == JsonValueKind.Null ? 0 : 1) != number)
        {
            return false;
        }

        return SafeAssembly([JsonSerializer.Serialize(new { symbols, relationships, sourceEvidence = evidence })], secrets);
    }

    private static bool ReadbackRequest(JsonElement root, IReadOnlyList<string> secrets)
    {
        if (!Fields(root, "model", "messages", "stream", "think", "format", "options") ||
            !root.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array ||
            messages.GetArrayLength() is < 1 or > MaxSegments ||
            (root.TryGetProperty("stream", out var stream) && stream.ValueKind != JsonValueKind.False) ||
            (root.TryGetProperty("think", out var think) && think.ValueKind != JsonValueKind.False) ||
            (root.TryGetProperty("format", out var format) && (format.ValueKind != JsonValueKind.String || format.GetString() != "json")))
        {
            return false;
        }

        var texts = new List<string>();
        string? includedModel = null;
        if (root.TryGetProperty("model", out var model))
        {
            if (model.ValueKind != JsonValueKind.String ||
                !CodingAssistant.Domain.Inference.ModelName.IsValidLocal(model.GetString()!))
            {
                return false;
            }

            includedModel = model.GetString()!;
            if (!SafeAssembly([includedModel], secrets))
            {
                return false;
            }
        }

        var bodies = 0;
        foreach (var message in messages.EnumerateArray())
        {
            if (!Fields(message, "role", "content") || !TryString(message, "role", out var role) ||
                role is not ("system" or "user" or "assistant"))
            {
                return false;
            }

            if (message.TryGetProperty("content", out var content))
            {
                if (content.ValueKind != JsonValueKind.String)
                {
                    return false;
                }

                bodies++;
                texts.Add(content.GetString()!);
            }
        }

        if (bodies != 0 && bodies != messages.GetArrayLength())
        {
            return false;
        }

        if (root.TryGetProperty("options", out var options))
        {
            if (!Fields(options, "num_predict", "num_ctx", "temperature") ||
                !ReadbackInteger(options, "num_predict") || !ReadbackInteger(options, "num_ctx") ||
                (options.TryGetProperty("temperature", out var temperature) &&
                    (temperature.ValueKind != JsonValueKind.Number || !temperature.TryGetDouble(out var value) ||
                        !double.IsFinite(value) || value is < 0 or > 2)))
            {
                return false;
            }
        }

        // The model is a separate validated field; its inclusion must not increase the
        // original message segment limit of 36.
        return (texts.Count == 0 || SafeAssembly(texts, secrets)) &&
            (includedModel is null || SafeAssembly([includedModel + string.Concat(texts)], secrets));
    }

    private static bool ReadbackResponse(JsonElement root, IReadOnlyList<string> secrets)
    {
        string[] integers = ["prompt_eval_count", "eval_count", "total_duration", "load_duration", "prompt_eval_duration", "eval_duration"];
        if (!Fields(root, ["done", "done_reason", "message", .. integers]) ||
            !root.EnumerateObject().Any() || !integers.All(name => ReadbackInteger(root, name)) ||
            (root.TryGetProperty("done", out var done) && done.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) ||
            (root.TryGetProperty("done_reason", out var reason) &&
                (reason.ValueKind != JsonValueKind.String || reason.GetString() is not ("stop" or "length" or "load" or "unload"))))
        {
            return false;
        }

        return !root.TryGetProperty("message", out var message) ||
            (Fields(message, "role", "content") && TryString(message, "role", out var role) && role == "assistant" &&
                (!message.TryGetProperty("content", out var content) ||
                    (content.ValueKind == JsonValueKind.String && SafeAssembly([content.GetString()!], secrets))));
    }

    private static bool ReadbackInteger(JsonElement root, string name) =>
        !root.TryGetProperty(name, out var value) || (value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out var number) && number is >= 0 and <= 9_007_199_254_740_991L);
}
