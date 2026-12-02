using System.Security.Cryptography;
using System.Text;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;

namespace CodingAssistant.Application.Skills;

public sealed record SkillReference(string RelativePath, string SourceUrl, string ContentSha256, string Text);

public sealed record SkillCatalogEntry(
    string Name, string Description, string Version, string SourceUrl, string SourceCommit, string ContentSha256,
    string License, string Compatibility, AgentRole Role, string Scope, int MaximumBytes,
    IReadOnlyList<string> RequiredToolCategories, string Instructions, string? SkillFileSha256 = null,
    IReadOnlyList<SkillReference>? References = null);

/// <summary>
/// The fixed, embedded, repository-owned skill candidates (ported from v1 <c>SkillCatalog</c>). The
/// SKILL.md files are byte-identical to v1, so the pinned hashes still apply. Reading the catalog is
/// read-only: there is no external import, file lookup, approval or activation here.
/// </summary>
public static class SkillCatalog
{
    public const int MaximumBytes = 4096;
    private const string SourceCommit = "e12ea7c3b86b03abef633ddc7003d0e284722b89";
    private const string QaReferenceCommit = "981d9c09e5f74c361181349cb47be2625941c861";
    private const string QaReferencePath = "references/review-checklist.md";
    private const string QaReferenceHash = "6d95a95fba86e0d733de6e5c2f598342c0cff8c48ad0dfbb48aa2199c0d42d3d";
    private const string QaPackageHash = "057bbd8f17179ac760ea38eec4255700419e5fc673d785e0809ab5ccc00e86d4";
    private const string RepositoryUrl = "https://github.com/dvdhtzr/CodingAssistant/blob/";

    private static readonly Pin[] Pins =
    [
        new("requirements-discovery", AgentRole.ProductOwner, "product-discovery",
            "8caf936b87f8c9518d62cebbb9f77661e2422a6720f54de6956a2c79fcfd26b3"),
        new("architecture-tradeoffs", AgentRole.SolutionArchitect, "architecture-review",
            "220ea05969fc7e37dd98e74a323a648987e4e9390c6621859213562da828d5f8"),
        new("static-web-verification", AgentRole.QaEngineer, "static-code-review",
            "a44462505576db34ccf61b57aa9952281828ced76402111389007c50f5f391e6"),
    ];

    private static readonly Lazy<IReadOnlyList<SkillCatalogEntry>> Entries = new(() => [.. Pins.Select(Read)]);

    public static IReadOnlyList<SkillCatalogEntry> All => Entries.Value;

    public static SkillCatalogEntry Find(string? name) =>
        All.SingleOrDefault(s => s.Name == name) ?? throw new DomainException(ErrorCode.NotFound);

    /// <summary>Instructions plus any references, as given to the model after owner approval.</summary>
    public static string InstructionContext(SkillCatalogEntry skill) =>
        skill.Instructions + string.Concat((skill.References ?? []).Select(reference =>
            "\n\nOWNER-REVIEWED ADVISORY REFERENCE (" + reference.RelativePath + "):\n" + reference.Text));

    public static string PackageHash(string skillHash, string relativePath, string referenceHash) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            "codingassistant-skill-package-v1\n" + skillHash + "\n" + relativePath + "\n" + referenceHash + "\n")));

    /// <summary>
    /// Parses a SKILL.md: exactly the two front-matter fields, then instructions. The hash is over
    /// UTF-8 text with LF line endings, so a CRLF checkout still verifies.
    /// </summary>
    public static (string Description, string Instructions) Validate(byte[] data, string name, string expectedSha256)
    {
        var canonical = CanonicalText(data);
        if (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))) != expectedSha256)
        {
            throw new DomainException(ErrorCode.SkillContentInvalid);
        }

        var lines = canonical.Split('\n');
        if (lines.Length < 7 || lines[0] != "---" || lines[1] != "name: " + name ||
            !lines[2].StartsWith("description: ", StringComparison.Ordinal) || lines[3] != "---" || lines[4] != "" ||
            name.Length is < 1 or > 64 || name.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-'))
        {
            throw new DomainException(ErrorCode.SkillContentInvalid);
        }

        var description = lines[2]["description: ".Length..];
        var instructions = string.Join("\n", lines.Skip(5)).TrimEnd('\n');
        return description.Length is < 1 or > 160 || string.IsNullOrWhiteSpace(instructions) ||
            description.Any(c => c is ':' or '[' or ']' or '{' or '}' or '&' or '*' or '!' or '|' or '>') ||
            instructions.Contains("---", StringComparison.Ordinal)
            ? throw new DomainException(ErrorCode.SkillContentInvalid)
            : (description, instructions);
    }

    /// <summary>Only the one allow-listed reference path is accepted; no traversal or other files.</summary>
    public static string ValidateReference(byte[] data, string relativePath, string expectedHash)
    {
        if (relativePath != QaReferencePath)
        {
            throw new DomainException(ErrorCode.SkillScopeDenied);
        }

        var text = CanonicalText(data);
        return string.IsNullOrWhiteSpace(text) || text.Any(c => char.IsControl(c) && c != '\n') ||
            text.Contains("---", StringComparison.Ordinal) ||
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))) != expectedHash
            ? throw new DomainException(ErrorCode.SkillContentInvalid)
            : text.TrimEnd('\n');
    }

    private static SkillCatalogEntry Read(Pin pin)
    {
        if (!AgentRoster.Get(pin.Role).AllowedSkillScopes.Contains(pin.Scope))
        {
            throw new DomainException(ErrorCode.SkillScopeDenied);
        }

        var (description, instructions) = Validate(Resource($"Skills.{pin.Name}.SKILL.md"), pin.Name, pin.Hash);
        var entry = new SkillCatalogEntry(pin.Name, description, "1",
            RepositoryUrl + SourceCommit + "/src/CodingAssistant.Api/Skills/" + pin.Name + "/SKILL.md",
            SourceCommit, pin.Hash, "UNSPECIFIED_REPOSITORY_OWNED",
            "MAF local Ollama instruction-only candidate; live activation not qualified",
            pin.Role, pin.Scope, MaximumBytes, [], instructions);
        if (pin.Name != "static-web-verification")
        {
            return entry;
        }

        var reference = ValidateReference(Resource("Skills.static-web-verification.references.review-checklist.md"),
            QaReferencePath, QaReferenceHash);
        var packageHash = PackageHash(pin.Hash, QaReferencePath, QaReferenceHash);
        if (packageHash != QaPackageHash)
        {
            throw new DomainException(ErrorCode.SkillContentInvalid);
        }

        var package = entry with
        {
            Version = "2",
            SourceCommit = QaReferenceCommit,
            SourceUrl = RepositoryUrl + QaReferenceCommit + "/src/CodingAssistant.Api/Skills/static-web-verification/SKILL.md",
            ContentSha256 = packageHash,
            Compatibility = "MAF local Ollama fixed instruction/reference package; live activation not qualified",
            SkillFileSha256 = pin.Hash,
            References = [new SkillReference(QaReferencePath,
                RepositoryUrl + QaReferenceCommit + "/src/CodingAssistant.Api/Skills/static-web-verification/" + QaReferencePath,
                QaReferenceHash, reference)],
        };
        return Encoding.UTF8.GetByteCount(InstructionContext(package)) > MaximumBytes
            ? throw new DomainException(ErrorCode.SkillContentInvalid)
            : package;
    }

    private static byte[] Resource(string name)
    {
        using var stream = typeof(SkillCatalog).Assembly.GetManifestResourceStream(name)
            ?? throw new DomainException(ErrorCode.SkillContentInvalid);
        if (stream.Length is <= 0 or > MaximumBytes)
        {
            throw new DomainException(ErrorCode.SkillContentInvalid);
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static string CanonicalText(byte[] data)
    {
        if (data.Length is <= 0 or > MaximumBytes || data.Any(b => b < 32 && b is not (10 or 13)))
        {
            throw new DomainException(ErrorCode.SkillContentInvalid);
        }

        try
        {
            var text = new UTF8Encoding(false, true).GetString(data).Replace("\r\n", "\n", StringComparison.Ordinal);
            return text.Contains('\r') ? throw new DomainException(ErrorCode.SkillContentInvalid) : text;
        }
        catch (DecoderFallbackException)
        {
            throw new DomainException(ErrorCode.SkillContentInvalid);
        }
    }

    private sealed record Pin(string Name, AgentRole Role, string Scope, string Hash);
}
