using System.Text.RegularExpressions;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

/// <summary>Framework identity layered on a language target; it never replaces the language identity.</summary>
public enum DocumentationFramework
{
    React,
    Unity,
}

/// <summary>Host-owned framework and version binding for framework-aware retrieval.</summary>
public sealed record ProjectFrameworkTarget(DocumentationFramework Framework, string FrameworkVersion)
{
    public const string Protocol = "codingassistant-project-framework-target-v1";
    private static readonly Regex ReactVersion = new("^19\\.[0-9]+(?:\\.[0-9]+)?$", RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));
    private static readonly Regex UnityVersion = new("^6000\\.[0-9]+\\.[0-9]+f[0-9]+$", RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    public DocumentationLanguage RequiredLanguage => LanguageFor(Framework);

    public static DocumentationLanguage LanguageFor(DocumentationFramework framework) => framework switch
    {
        DocumentationFramework.React => DocumentationLanguage.JavaScript,
        DocumentationFramework.Unity => DocumentationLanguage.CSharp,
        _ => throw new DomainException(ErrorCode.InvalidInput),
    };

    public ProjectFrameworkTarget Require()
    {
        if (!Enum.IsDefined(Framework) || FrameworkVersion is not { Length: > 0 and <= 16 } ||
            FrameworkVersion.Trim() != FrameworkVersion || FrameworkVersion.Any(char.IsControl) ||
            (Framework == DocumentationFramework.React && !ReactVersion.IsMatch(FrameworkVersion)) ||
            (Framework == DocumentationFramework.Unity && !UnityVersion.IsMatch(FrameworkVersion)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return this;
    }

    /// <summary>The digest that will bind framework-aware retrieval and invalidate stale approvals.</summary>
    public string Digest() => CanonicalJson.Hash(new
    {
        protocol = Protocol,
        framework = Framework.ToString(),
        frameworkVersion = FrameworkVersion,
    }).Value;
}
