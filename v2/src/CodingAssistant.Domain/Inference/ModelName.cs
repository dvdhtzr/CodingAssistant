using System.Text.RegularExpressions;

namespace CodingAssistant.Domain.Inference;

/// <summary>
/// Rules for local Ollama model names (ported from v1 <c>LocalOllamaModelCatalog.ValidLocalName</c>).
/// A valid name is not an authorization: callers must also find the exact name among the models
/// installed locally. Cloud and remote tags are always rejected.
/// </summary>
public static partial class ModelName
{
    public static bool IsValidLocal(string? name) =>
        name is { Length: > 0 and <= 160 } &&
        Pattern().IsMatch(name) &&
        !name.StartsWith("cloud/", StringComparison.OrdinalIgnoreCase) &&
        !name.StartsWith("remote/", StringComparison.OrdinalIgnoreCase) &&
        !name.EndsWith(":cloud", StringComparison.OrdinalIgnoreCase) &&
        !name.EndsWith("-cloud", StringComparison.OrdinalIgnoreCase);

    public static string Require(string? name) =>
        IsValidLocal(name) ? name! : throw new DomainException(ErrorCode.InvalidModel);

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(?::[A-Za-z0-9][A-Za-z0-9._-]{0,63})?\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
