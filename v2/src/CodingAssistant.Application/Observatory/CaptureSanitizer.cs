using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Observatory;

/// <summary>Owns sanitized UTF-8 bytes; dispose after encryption or delivery. Never logs content.</summary>
public sealed class SanitizedCapture : IDisposable
{
    private readonly byte[] _bytes;

    internal SanitizedCapture(byte[] bytes, bool redacted)
    {
        _bytes = bytes;
        Redacted = redacted;
    }

    public ReadOnlyMemory<byte> Bytes => _bytes;

    public bool Redacted { get; }

    public void Dispose() => CryptographicOperations.ZeroMemory(_bytes);
}

/// <summary>
/// Conservative whole-segment omission. Callers must independently establish source ownership
/// and supply current known secret values. This is not an authorization or universal secret detector.
/// No production caller until qualification; never accepts partial streaming chunks.
/// </summary>
public static partial class CaptureSanitizer
{
    private const int MaxSegments = 36;
    private const int MaxKnownSecrets = 64;
    private const int MaxSecretChars = 4096;

    private static readonly Regex Suspicious = new(
        @"(?i)(?:<\s*/?\s*think\b|\b(?:authorization|bearer|password|passwd|secret|api[_ -]?key|access[_ -]?token|refresh[_ -]?token|owner[_ -]?token|session[_ -]?token|token|private[_ -]?key|credentials?|thinking|reasoning|headers?|cookies?|query[_ -]?string|stack[_ -]?trace)\b\s*[""']?\s*[:=]|\bbearer\s+\S|-----BEGIN |\b(?:https?|file)://|\b[a-z]:[\\/]|\\\\|/(?:home|Users|root|etc|var|tmp)/|\b[a-z0-9_+/=-]{40,}\b|\\u[0-9a-f]{4})",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly HashSet<string> ForbiddenNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "authorization", "headers", "cookie", "cookies", "password", "passwd", "secret", "apikey",
        "accesstoken", "refreshtoken", "ownertoken", "sessiontoken", "token", "privatekey", "credentials",
        "thinking", "reasoning", "reasoningcontent", "exception", "stacktrace", "url", "querystring",
    };

    /// <summary>Returns null for omitted content. Segments must be complete and from the same authorized project.</summary>
    public static SanitizedCapture? Text(ProjectId project, ProjectId sourceProject, CaptureClassification classification,
        IReadOnlyList<string> segments, IReadOnlyList<string> knownSecrets)
    {
        if (!SameProject(project, sourceProject) || classification is not (CaptureClassification.Instructions or
            CaptureClassification.Context or CaptureClassification.Response or CaptureClassification.AtlasArguments or
            CaptureClassification.AtlasResult) || !SafeAssembly(segments, knownSecrets))
        {
            return null;
        }

        return Encode(new { segments }, false);
    }

    internal static bool SameProject(ProjectId project, ProjectId sourceProject) =>
        HexId.IsValid(project.Value) && project == sourceProject;

    internal static bool Bounded(string value) =>
        value.Length <= CaptureLimits.MaxCaptureBytes && Encoding.UTF8.GetByteCount(value) <= CaptureLimits.MaxCaptureBytes;

    internal static bool SafeAssembly(IReadOnlyList<string> segments, IReadOnlyList<string> knownSecrets)
    {
        if (segments.Count is < 1 or > MaxSegments || knownSecrets.Count > MaxKnownSecrets ||
            knownSecrets.Any(s => string.IsNullOrEmpty(s) || s.Length > MaxSecretChars))
        {
            return false;
        }

        long length = 0;
        foreach (var segment in segments)
        {
            if (segment is null || !Bounded(segment) || (length += Encoding.UTF8.GetByteCount(segment)) > CaptureLimits.MaxCaptureBytes)
            {
                return false;
            }
        }

        try
        {
            // Assemble before scanning to catch secrets split across message boundaries.
            // A second normalized alphanumeric comparison detects punctuation/whitespace splits.
            var joined = string.Concat(segments);
            if (!SafeCombined(joined, knownSecrets))
            {
                return false;
            }

            var decoded = new List<string>();
            foreach (var segment in segments)
            {
                var trimmed = segment.AsSpan().TrimStart();
                if (!trimmed.IsEmpty && trimmed[0] is '{' or '[')
                {
                    using var json = JsonDocument.Parse(segment, new JsonDocumentOptions { MaxDepth = 32 });
                    if (!CollectNested(json.RootElement, decoded))
                    {
                        return false;
                    }
                }
                else
                {
                    decoded.Add(segment);
                }
            }

            return SafeCombined(string.Concat(decoded), knownSecrets);
        }
        catch (Exception error) when (error is ArgumentException or JsonException)
        {
            return false;
        }
    }

    private static bool SafeCombined(string value, IReadOnlyList<string> knownSecrets)
    {
        var normalized = value.Normalize(NormalizationForm.FormKC);
        var compact = Compact(normalized);
        return !UnsafeText(normalized) && !knownSecrets.Any(secret =>
            normalized.Contains(secret.Normalize(NormalizationForm.FormKC), StringComparison.OrdinalIgnoreCase) ||
            (Compact(secret) is { Length: > 0 } needle && compact.Contains(needle, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool CollectNested(JsonElement element, List<string> decoded)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    if (!names.Add(property.Name) || ForbiddenNames.Contains(Compact(property.Name)) ||
                        !SafeCombined(property.Name, []) || !CollectNested(property.Value, decoded))
                    {
                        return false;
                    }
                }

                return true;
            case JsonValueKind.Array:
                return element.EnumerateArray().All(item => CollectNested(item, decoded));
            case JsonValueKind.String:
                var text = element.GetString() ?? "";
                if (!SafeCombined(text, []))
                {
                    return false;
                }

                decoded.Add(text);
                return true;
            case JsonValueKind.Number:
                decoded.Add(element.GetRawText());
                return true;
            default:
                return true;
        }
    }

    private static bool UnsafeText(string value) =>
        value.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) || Suspicious.IsMatch(value);

    private static string Compact(string value) =>
        new(value.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit).ToArray());

    internal static SanitizedCapture? Encode<T>(T content, bool redacted)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(content, JsonSerializerOptions.Web);
        if (bytes.Length <= CaptureLimits.MaxCaptureBytes)
        {
            return new SanitizedCapture(bytes, redacted);
        }

        CryptographicOperations.ZeroMemory(bytes);
        return null;
    }
}
