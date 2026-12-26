using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

/// <summary>Host-owned language identity for a project. It is explicit, versioned and hash-bound.</summary>
public sealed record ProjectLanguageTarget(DocumentationLanguage Language, string LanguageVersion,
    string RuntimeFamily, DocumentationStability Stability)
{
    public const string Protocol = "codingassistant-project-language-target-v1";

    public ProjectLanguageTarget Require()
    {
        if (!Enum.IsDefined(Language) || !DocumentationVersion.IsValid(Language, LanguageVersion) ||
            RuntimeFamily is not { Length: > 0 and <= 80 } || RuntimeFamily.Trim() != RuntimeFamily ||
            RuntimeFamily.Any(char.IsControl) || !Enum.IsDefined(Stability))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return this;
    }

    /// <summary>The digest included in work and retrieval bindings; it never selects a default version.</summary>
    public string Digest() => CanonicalJson.Hash(new
    {
        protocol = Protocol,
        language = Language.ToString(),
        languageVersion = LanguageVersion,
        runtimeFamily = RuntimeFamily,
        stability = Stability.ToString(),
    }).Value;
}
