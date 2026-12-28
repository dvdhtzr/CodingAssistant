using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

/// <summary>
/// One place documentation may come from. A profile is repository-owned data, reviewed like code and
/// read-only at runtime: there is no import, no edit path and no way for a caller, a model or a fetched
/// page to add one, widen one or raise its authority. A profile grants nothing by itself; fetching needs
/// the owner's separate, explicit switch and approval.
/// </summary>
/// <param name="ProfileId">Stable slug, lowercase, used in snapshots and evidence.</param>
/// <param name="ProfileVersion">Increases whenever any other field changes.</param>
/// <param name="MinimumVersion">The earliest language version this profile serves.</param>
/// <param name="MaximumVersion">The latest, or null when the profile is open above.</param>
/// <param name="Host">Exactly one DNS host. Not a pattern and not a list a caller may extend.</param>
/// <param name="VersionInPath">True when the site puts the documentation version in the path.</param>
/// <param name="VersionPathComponents">How many dotted components form that path segment.</param>
/// <param name="PathPrefixes">The page paths this profile may read, below the version segment.</param>
/// <param name="ParserVersion">The text parser a snapshot of this profile must have been made by.</param>
/// <param name="ChunkerVersion">The chunker likewise. Named here; neither exists yet.</param>
public sealed record DocumentationProfile(
    string ProfileId,
    int ProfileVersion,
    DocumentationLanguage Language,
    string MinimumVersion,
    string? MaximumVersion,
    DocumentationAuthority Authority,
    DocumentationStability Stability,
    string Host,
    bool VersionInPath,
    int VersionPathComponents,
    IReadOnlyList<string> PathPrefixes,
    string ContentType,
    string License,
    string ParserVersion,
    string ChunkerVersion,
    int MaximumFetchBytes,
    int MaximumPagesPerFetch,
    DocumentationFramework? Framework = null,
    string? FrameworkVersion = null)
{
    public const int MaximumPathPrefixes = 16;
    public const int MinimumFetchBytes = 4_096;
    public const int LargestFetchBytes = 1_048_576;

    /// <summary>The only media types a documentation page may be served as.</summary>
    public static readonly IReadOnlyList<string> ContentTypes = ["text/html", "text/plain"];

    /// <summary>Validates every field and returns the profile, so a caller can chain it.</summary>
    public DocumentationProfile Require()
    {
        if (!Slug(ProfileId, 60) || ProfileVersion is < 1 or > 999 || !Enum.IsDefined(Language) ||
            !Enum.IsDefined(Stability) || !ContentTypes.Contains(ContentType, StringComparer.Ordinal) ||
            (Framework is null) != (FrameworkVersion is null) ||
            !Text(License, 120) || !Slug(ParserVersion, 40) || !Slug(ChunkerVersion, 40) ||
            MaximumFetchBytes is < MinimumFetchBytes or > LargestFetchBytes ||
            MaximumPagesPerFetch is < 1 or > 64 || !ValidHost() || !ValidVersions() || !ValidPrefixes())
        {
            throw new DomainException(ErrorCode.InvalidProfile);
        }

        if (Framework is not null && Language != ProjectFrameworkTarget.LanguageFor(Framework.Value))
        {
            throw new DomainException(ErrorCode.InvalidProfile);
        }

        if (Framework is not null)
        {
            try
            {
                new ProjectFrameworkTarget(Framework.Value, FrameworkVersion!).Require();
            }
            catch (DomainException)
            {
                throw new DomainException(ErrorCode.InvalidProfile);
            }
        }

        _ = DocumentationTrust.Require(Authority);
        return this;
    }

    /// <summary>The binding identity of this profile. A snapshot records it, so that a later edit to
    /// the profile cannot change what an existing snapshot claims to have come from.</summary>
    public string Digest()
    {
        _ = Require();
        return CanonicalJson.Hash(new
        {
            protocol = "codingassistant-documentation-profile-v1",
            ProfileId,
            ProfileVersion,
            Language,
            MinimumVersion,
            MaximumVersion,
            Authority,
            Stability,
            Host,
            VersionInPath,
            VersionPathComponents,
            PathPrefixes,
            ContentType,
            License,
            ParserVersion,
            ChunkerVersion,
            MaximumFetchBytes,
            MaximumPagesPerFetch,
            Framework,
            FrameworkVersion,
        }).Value;
    }

    /// <summary>True when this profile serves that exact language version.</summary>
    public bool Serves(DocumentationLanguage language, string? version)
    {
        _ = Require();
        return language == Language && DocumentationVersion.IsValid(language, version) &&
            DocumentationVersion.InRange(language, version, MinimumVersion, MaximumVersion);
    }

    /// <summary>The version segment this profile expects in a path, or null when it uses none.</summary>
    public string? Segment(string? version) => VersionInPath
        ? DocumentationVersion.PathSegment(Language, RequireServed(version), VersionPathComponents)
        : null;

    /// <summary>The version, having checked that this profile serves it.</summary>
    public string RequireServed(string? version) => Serves(Language, version)
        ? version!
        : throw new DomainException(ErrorCode.InvalidVersion);

    private bool ValidHost() =>
        Host.Length is >= 4 and <= 253 && Host == Host.ToLowerInvariant() && Host.Contains('.', StringComparison.Ordinal) &&
        !Host.StartsWith('.') && !Host.EndsWith('.') && !Host.Contains("..", StringComparison.Ordinal) &&
        Uri.CheckHostName(Host) == UriHostNameType.Dns;

    private bool ValidVersions() =>
        DocumentationVersion.IsValid(Language, MinimumVersion) &&
        (MaximumVersion is null ||
            (DocumentationVersion.IsValid(Language, MaximumVersion) &&
                DocumentationVersion.Compare(Language, MinimumVersion, MaximumVersion) <= 0)) &&
        (VersionInPath
            ? VersionPathComponents is >= 1 and <= 3
            : VersionPathComponents == 0);

    /// <summary>Sorted, distinct, each valid, and none containing another: a prefix that contains
    /// another is redundant, because the shorter one already allows those pages.</summary>
    private bool ValidPrefixes() =>
        PathPrefixes is { Count: >= 1 and <= MaximumPathPrefixes } &&
        PathPrefixes.All(DocumentationPath.IsValidPrefix) &&
        PathPrefixes.SequenceEqual(PathPrefixes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)) &&
        !PathPrefixes.Any(prefix => PathPrefixes.Any(other =>
            other != prefix && prefix.StartsWith(other, StringComparison.Ordinal)));

    private static bool Text(string value, int maximum) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);

    private static bool Slug(string value, int maximum) =>
        value.Length is > 0 && value.Length <= maximum && !value.StartsWith('-') && !value.EndsWith('-') &&
        !value.Contains("--", StringComparison.Ordinal) &&
        value.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '.') &&
        value.Any(c => c is >= 'a' and <= 'z');
}
