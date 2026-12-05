using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Observatory;

public static partial class CaptureSanitizer
{
    /// <summary>A Detailed projection of actual prepared messages, preserving order and omission positions.
    /// No hash exemption or reconstruction. Known secret detection spans the whole request.</summary>
    public static SanitizedCapture? DetailedPrepared(ProjectId project, string body,
        CaptureClassification classification, IReadOnlyList<string> secrets)
    {
        if (!HexId.IsValid(project.Value) || !Bounded(body) ||
            classification is not (CaptureClassification.Instructions or CaptureClassification.Context))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !UniqueFields(root) ||
                !root.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array ||
                messages.GetArrayLength() is < 1 or > MaxSegments)
            {
                return null;
            }

            var parts = new List<(string Role, string Text)>();
            foreach (var message in messages.EnumerateArray())
            {
                if (message.ValueKind != JsonValueKind.Object || !TryString(message, "role", out var role) ||
                    role is not ("system" or "user" or "assistant") || !TryString(message, "content", out var content))
                {
                    return null;
                }

                parts.Add((role, content));
            }

            var normalized = parts.Select(p => p.Text.Normalize(NormalizationForm.FormKC)).ToArray();
            var assembled = string.Concat(normalized);
            if (!Bounded(assembled) || secrets.Count > MaxKnownSecrets ||
                secrets.Any(secret => string.IsNullOrEmpty(secret) || secret.Length > MaxSecretChars))
            {
                return null;
            }

            var compact = Compact(assembled);
            var denyAll = secrets.Any(secret =>
                assembled.Contains(secret.Normalize(NormalizationForm.FormKC), StringComparison.OrdinalIgnoreCase) ||
                (Compact(secret) is { Length: > 0 } needle && compact.Contains(needle, StringComparison.OrdinalIgnoreCase)));
            // First reject unsafe complete messages. Do not extend an already-omitted
            // hash-shaped token into a neighbouring natural-language message merely
            // because the diagnostic scanner concatenated their contents.
            var candidates = parts.Select((part, index) =>
                (Index: index, part.Role, part.Text, Safe: !denyAll && SafeAssembly([part.Text], secrets))).ToArray();

            // Recheck all surviving bodies together across both roles, including decoded
            // nested values and newly adjacent segments. Unknown split tokens remain
            // forbidden when both fragments would otherwise survive.
            var retained = candidates.Where(p => p.Safe).Select(p => p.Text).ToArray();
            var safeTogether = retained.Length > 0 && SafeAssembly(retained, secrets);
            var selected = candidates.Where(p =>
                (p.Role == "system") == (classification == CaptureClassification.Instructions)).ToArray();
            var projection = selected.Select(p => p.Safe && safeTogether
                ? new { index = p.Index, role = p.Role, content = (string?)p.Text, omitted = false }
                : new { index = p.Index, role = p.Role, content = (string?)null, omitted = true }).ToArray();
            return projection.Length == 0 ? null : Encode(new { messages = projection }, projection.Any(p => p.omitted));
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Exact host Atlas result projection. Its validated source digest already exists
    /// in the consultation receipt; do not exempt arbitrary hash-shaped free text.</summary>
    public static SanitizedCapture? AtlasResult(ProjectId project, AtlasInspection inspection,
        string result, IReadOnlyList<string> secrets)
    {
        if (!HexId.IsValid(project.Value) || !Bounded(result) || !Sha256Hex.IsValid(inspection.SourceRevision))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(result, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !UniqueFields(root) ||
                !TryString(root, "Name", out var name) || name != inspection.Name ||
                !TryString(root, "SourceRevision", out var revision) || revision != inspection.SourceRevision ||
                !root.TryGetProperty("ResultCount", out var count) || count.GetInt32() != inspection.ResultCount)
            {
                return null;
            }

            // Explicitly define the protected representation rather than relying on
            // dictionary-key serializer conventions. Retain only actual observed fields.
            if (name is not ("atlas.find_symbols" or "atlas.get_relationships" or "atlas.source_excerpt") ||
                inspection.ResultCount is < 0 or > 16 ||
                !TryString(root, "Coverage", out var coverage) ||
                coverage is not ("SYNTAX_ONLY" or "PARTIAL_SYNTAX" or "STATIC_SEMANTIC" or "PARTIAL_SEMANTIC") ||
                !root.TryGetProperty("Symbols", out var symbols) || symbols.ValueKind != JsonValueKind.Array ||
                !root.TryGetProperty("Relationships", out var relationships) || relationships.ValueKind != JsonValueKind.Array ||
                !root.TryGetProperty("SourceEvidence", out var evidence) ||
                evidence.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null) ||
                symbols.GetArrayLength() + relationships.GetArrayLength() +
                    (evidence.ValueKind == JsonValueKind.Null ? 0 : 1) != inspection.ResultCount)
            {
                return null;
            }

            var projection = new
            {
                name,
                coverage,
                resultCount = inspection.ResultCount,
                symbols,
                relationships,
                sourceEvidence = evidence,
            };
            var json = JsonSerializer.Serialize(projection, JsonSerializerOptions.Web);
            return SafeAssembly([json], secrets) ? Encode(projection, true) : null;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>A safe encrypted marker, not content or a claim about why an arbitrary secret was detected.</summary>
    public static SanitizedCapture Omitted() =>
        Encode(new { omitted = true, reason = "ContentUnavailableOrUnsafe" }, true)!;
}
