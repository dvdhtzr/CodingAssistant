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
            // Mark every segment touched by a suspicious match, including matches spanning messages.
            var unsafeParts = new bool[parts.Count];
            var offset = 0;
            var matches = Suspicious.Matches(assembled);
            for (var i = 0; i < parts.Count; i++)
            {
                var end = offset + normalized[i].Length;
                unsafeParts[i] = matches.Any(match => match.Index < end && match.Index + match.Length > offset);
                offset = end;
            }

            var selected = new List<(int Index, string Role, string Text, bool Safe)>();
            for (var i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                if ((part.Role == "system") != (classification == CaptureClassification.Instructions))
                {
                    continue;
                }

                selected.Add((i, part.Role, part.Text,
                    !denyAll && !unsafeParts[i] && SafeAssembly([part.Text], secrets)));
            }

            // Recheck the retained assembly after omissions. If removing segments creates ambiguity,
            // suppress all selected bodies rather than emit a split credential.
            var retained = selected.Where(p => p.Safe).Select(p => p.Text).ToArray();
            var safeTogether = retained.Length > 0 && SafeAssembly(retained, secrets);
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

            var projection = root.EnumerateObject()
                .Where(p => p.Name is "Name" or "Coverage" or "ResultCount" or "Symbols" or "Relationships" or "SourceEvidence")
                .ToDictionary(p => p.Name, p => p.Value);
            var json = JsonSerializer.Serialize(projection);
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
