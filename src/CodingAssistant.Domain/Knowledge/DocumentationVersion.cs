using System.Globalization;

namespace CodingAssistant.Domain.Knowledge;

/// <summary>
/// The language version a project targets, as text plus a deterministic comparison. There is no
/// default and no "latest": a caller that does not know the version must record that it does not,
/// rather than have one chosen here.
/// </summary>
public static class DocumentationVersion
{
    public const int MaximumLength = 16;

    /// <summary>The earliest ECMAScript edition year this model accepts.</summary>
    private const int FirstEcmaScriptYear = 2015;

    private const int LastEcmaScriptYear = 2999;

    public static bool IsValid(DocumentationLanguage language, string? version) =>
        Enum.IsDefined(language) && version is not null && Parse(language, version) is not null;

    public static string Require(DocumentationLanguage language, string? version) =>
        IsValid(language, version) ? version! : throw new DomainException(ErrorCode.InvalidVersion);

    /// <summary>
    /// Negative when <paramref name="left"/> is the earlier version, zero when they are the same
    /// version, positive when it is the later one. Both must be valid for the same language.
    /// </summary>
    public static int Compare(DocumentationLanguage language, string? left, string? right)
    {
        var first = Parse(language, Require(language, left))!;
        var second = Parse(language, Require(language, right))!;
        for (var index = 0; index < Math.Max(first.Count, second.Count); index++)
        {
            var difference = Component(first, index).CompareTo(Component(second, index));
            if (difference != 0)
            {
                return difference < 0 ? -1 : 1;
            }
        }

        return 0;
    }

    /// <summary>True when <paramref name="version"/> is within the inclusive range, open above when
    /// <paramref name="maximum"/> is absent.</summary>
    public static bool InRange(DocumentationLanguage language, string? version, string minimum, string? maximum) =>
        Compare(language, version, minimum) >= 0 &&
        (maximum is null || AtOrBelow(language, version, maximum));

    /// <summary>
    /// True when the version is at or below a bound, reading the bound at the precision it was written
    /// with: a maximum of <c>3.13</c> includes <c>3.13.2</c>, because it names a minor version and not
    /// one exact release. A maximum of <c>3.13.1</c> does mean that release.
    /// </summary>
    public static bool AtOrBelow(DocumentationLanguage language, string? version, string? maximum)
    {
        var parts = Parse(language, Require(language, version))!;
        var bound = Parse(language, Require(language, maximum))!;
        for (var index = 0; index < bound.Count; index++)
        {
            var difference = Component(parts, index).CompareTo(bound[index]);
            if (difference != 0)
            {
                return difference < 0;
            }
        }

        return true;
    }

    /// <summary>
    /// The leading components of a version, joined again, as a documentation site writes them in a
    /// path: two components give <c>3.13</c> from <c>3.13.1</c>. ECMAScript has one component.
    /// </summary>
    public static string PathSegment(DocumentationLanguage language, string? version, int components)
    {
        var parts = Parse(language, Require(language, version))!;
        if (components < 1 || components > parts.Count)
        {
            throw new DomainException(ErrorCode.InvalidVersion);
        }

        return language == DocumentationLanguage.JavaScript
            ? "ES" + parts[0].ToString(CultureInfo.InvariantCulture)
            : string.Join('.', parts.Take(components).Select(p => p.ToString(CultureInfo.InvariantCulture)));
    }

    private static int Component(IReadOnlyList<int> parts, int index) => index < parts.Count ? parts[index] : 0;

    /// <summary>
    /// The comparable components, or null when the text is not a version this model accepts.
    /// JavaScript is an ECMAScript edition year, <c>ES2024</c>; every other language is one to three
    /// dotted numbers with no leading zeros, no sign and no suffix.
    /// </summary>
    private static IReadOnlyList<int>? Parse(DocumentationLanguage language, string version)
    {
        if (version.Length is 0 or > MaximumLength)
        {
            return null;
        }

        if (language == DocumentationLanguage.JavaScript)
        {
            return version.Length == 6 && version.StartsWith("ES", StringComparison.Ordinal) &&
                Number(version.AsSpan(2)) is { } year && year >= FirstEcmaScriptYear && year <= LastEcmaScriptYear
                ? [year]
                : null;
        }

        var parts = new List<int>();
        foreach (var range in version.Split('.'))
        {
            if (parts.Count == 3 || Number(range) is not { } component)
            {
                return null;
            }

            parts.Add(component);
        }

        return parts;
    }

    /// <summary>A decimal number of one to four digits, with no leading zero unless it is zero.</summary>
    private static int? Number(ReadOnlySpan<char> text)
    {
        if (text.Length is 0 or > 4 || (text.Length > 1 && text[0] == '0'))
        {
            return null;
        }

        var value = 0;
        foreach (var character in text)
        {
            if (character is < '0' or > '9')
            {
                return null;
            }

            value = (value * 10) + (character - '0');
        }

        return value;
    }
}
