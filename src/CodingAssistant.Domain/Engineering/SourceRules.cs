using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodingAssistant.Domain.Engineering;

/// <summary>
/// v1's source path and content rules (<c>ProjectDraftStore.SafePath</c> and <c>ValidateSource</c>), shared by
/// engineering runs and drafts. A path is a short, relative, non-hidden path with a known text extension.
/// </summary>
public static partial class SourceRules
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csproj", ".ts", ".tsx", ".js", ".jsx", ".css",
        ".html", ".json", ".md", ".txt", ".py", ".sln", ".yml", ".yaml",
    };

    /// <summary>Returns the path if it is safe; otherwise INVALID_PROJECT_PATH.</summary>
    public static string SafePath(string? path)
    {
        if (path is null || path.Length is < 3 or > 140 || path.StartsWith('/') || path.Contains('\\') ||
            path.Contains(':') || path.Contains("//", StringComparison.Ordinal))
        {
            throw new DomainException(ErrorCode.InvalidProjectPath);
        }

        var parts = path.Split('/');
        if (parts.Length > 4 || parts.Any(part => !Segment().IsMatch(part) || part is "." or ".." ||
            part.StartsWith('.') || part.EndsWith('.') ||
            part.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("artifacts", StringComparison.OrdinalIgnoreCase)) ||
            !Extensions.Contains(Path.GetExtension(path)))
        {
            throw new DomainException(ErrorCode.InvalidProjectPath);
        }

        return path;
    }

    public static bool IsSafePath(string? path)
    {
        try
        {
            return SafePath(path) == path;
        }
        catch (DomainException)
        {
            return false;
        }
    }

    /// <summary>
    /// Returns the normalized content (one fence unwrapped, trailing newline added). Content that is too
    /// short, too long or contains NUL is MODEL_OUTPUT_REJECTED; invalid JSON is STATIC_VALIDATION_FAILED.
    /// </summary>
    public static string ValidateSource(string path, string? source)
    {
        _ = SafePath(path);
        if (source is null || source.Length is < 4 or > EngineeringLimits.MaxFileCharacters || source.Contains('\0'))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        var value = source.Trim('\r', '\n');
        if (value.StartsWith("```", StringComparison.Ordinal))
        {
            var newline = value.IndexOf('\n');
            if (newline >= 0 && value.EndsWith("```", StringComparison.Ordinal))
            {
                value = value[(newline + 1)..^3].Trim('\r', '\n');
            }
        }

        if (value.Length is < 4 or > EngineeringLimits.MaxFileCharacters)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var _ = JsonDocument.Parse(value);
            }
            catch (JsonException)
            {
                throw new DomainException(ErrorCode.StaticValidationFailed);
            }
        }

        return value + "\n";
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,70}$", RegexOptions.CultureInvariant)]
    private static partial Regex Segment();
}
