using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

/// <summary>
/// What one exact piece of documentation was, and where it came from. A snapshot is immutable. If the
/// page changes later, a new snapshot is taken: an assignment already bound to this one keeps its
/// meaning. The snapshot is metadata only — the text itself lives in the approved knowledge source
/// version it accompanies, and nothing here is fetched, parsed or executed.
/// </summary>
/// <param name="LanguageVersion">The version the project targets, never a default chosen here.</param>
/// <param name="ProfileSha256">The digest of the profile this came from, as it was then.</param>
/// <param name="RequestedUrl">The address asked for, before canonicalization.</param>
/// <param name="DocumentVersion">The version the document itself states, as text.</param>
/// <param name="HeadingPath">The headings above the passage, outermost first.</param>
public sealed record DocumentationSnapshot(
    DocumentationLanguage Language,
    string LanguageVersion,
    string ProfileId,
    int ProfileVersion,
    string ProfileSha256,
    string RequestedUrl,
    string CanonicalUrl,
    DateTimeOffset RetrievedUtc,
    string ContentSha256,
    string DocumentVersion,
    IReadOnlyList<string> HeadingPath,
    DocumentationAuthority Authority,
    DocumentationStability Stability,
    string License,
    DocumentationCacheStatus CacheStatus,
    string ParserVersion,
    string ChunkerVersion,
    DocumentationFramework? Framework = null,
    string? FrameworkVersion = null)
{
    public const int MaximumMetadataBytes = 4_096;
    public const int MaximumHeadings = 8;
    public const int MaximumHeadingLength = 120;

    /// <summary>No documentation predates this; a retrieval time below it is a clock fault, not a fact.</summary>
    public static readonly DateTimeOffset EarliestRetrieval = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>The canonical metadata, having checked it against the profile it claims.</summary>
    public static string Serialize(DocumentationSnapshot value, DocumentationProfile profile, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(value);
        value.Require(profile, now);
        var bytes = CanonicalJson.Serialize(value);
        return bytes.Length > MaximumMetadataBytes
            ? throw new DomainException(ErrorCode.InvalidInput)
            : Encoding.UTF8.GetString(bytes);
    }

    /// <summary>
    /// Reads metadata back and refuses anything that is not exactly what <see cref="Serialize"/> writes:
    /// an unknown or duplicate property, a reordering, or any edit at all.
    /// </summary>
    public static DocumentationSnapshot Read(string json, DocumentationProfile profile, DateTimeOffset now)
    {
        try
        {
            var value = JsonSerializer.Deserialize<DocumentationSnapshot>(json, Options)
                ?? throw new DomainException(ErrorCode.InvalidInput);
            if (Serialize(value, profile, now) != json)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return value;
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }

    /// <summary>The binding identity an assignment pins, so that nothing can be substituted later.</summary>
    public string Digest(DocumentationProfile profile, DateTimeOffset now)
    {
        Require(profile, now);
        return CanonicalJson.Hash(new
        {
            protocol = "codingassistant-documentation-snapshot-v1",
            Language,
            LanguageVersion,
            ProfileId,
            ProfileVersion,
            ProfileSha256,
            CanonicalUrl,
            retrievedUtc = RetrievedUtc.ToUniversalTime().ToUnixTimeSeconds(),
            ContentSha256,
            DocumentVersion,
            HeadingPath,
            Authority,
            Stability,
            License,
            ParserVersion,
            ChunkerVersion,
            Framework,
            FrameworkVersion,
        }).Value;
    }

    /// <summary>
    /// Every cross-check between a snapshot and the profile it names. The cache status is deliberately
    /// outside the digest: the same documentation read from the cache is the same documentation.
    /// </summary>
    public void Require(DocumentationProfile profile, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _ = profile.Require();
        if (!Enum.IsDefined(Language) || !Enum.IsDefined(CacheStatus) || !Enum.IsDefined(Stability) ||
            Language != profile.Language || ProfileId != profile.ProfileId ||
            ProfileVersion != profile.ProfileVersion || ProfileSha256 != profile.Digest() ||
            (Framework is null) != (FrameworkVersion is null) ||
            Framework != profile.Framework || FrameworkVersion != profile.FrameworkVersion ||
            Authority != profile.Authority || Stability != profile.Stability ||
            License != profile.License || ParserVersion != profile.ParserVersion ||
            ChunkerVersion != profile.ChunkerVersion)
        {
            throw new DomainException(ErrorCode.InvalidProfile);
        }

        _ = DocumentationTrust.Require(Authority);
        _ = profile.RequireServed(LanguageVersion);
        // The retrieval time is one instant written one way: UTC, whole seconds. The digest reads it as
        // whole seconds, so two snapshots must not be able to differ only below that resolution.
        if (!Sha256Hex.IsValid(ContentSha256) || !Sha256Hex.IsValid(ProfileSha256) ||
            CanonicalUrl != DocumentationPath.Canonical(profile, LanguageVersion, RequestedUrl) ||
            !DocumentationPath.IsCanonical(profile, LanguageVersion, CanonicalUrl) ||
            !ValidDocumentVersion() || !ValidHeadings() ||
            (Framework is not null && DocumentVersion != FrameworkVersion) ||
            RetrievedUtc < EarliestRetrieval || RetrievedUtc > now ||
            RetrievedUtc.Offset != TimeSpan.Zero || RetrievedUtc.Ticks % TimeSpan.TicksPerSecond != 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }

    /// <summary>
    /// True when this snapshot describes the version the work targets. A snapshot for another version
    /// of the same language is not wrong — it is a mismatch the packet has to say out loud.
    /// </summary>
    public bool Matches(DocumentationLanguage language, string? version) =>
        language == Language && DocumentationVersion.IsValid(language, version) &&
        DocumentationVersion.Compare(language, version, LanguageVersion) == 0;

    private bool ValidDocumentVersion() =>
        DocumentVersion.Length is > 0 and <= DocumentationVersion.MaximumLength &&
        !DocumentVersion.Any(char.IsControl) && DocumentVersion.Trim() == DocumentVersion;

    private bool ValidHeadings() =>
        HeadingPath is { Count: >= 1 } && HeadingPath.Count <= MaximumHeadings &&
        HeadingPath.All(heading => heading.Length is > 0 and <= MaximumHeadingLength &&
            !heading.Any(char.IsControl) && heading.Trim() == heading);
}
