using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

/// <summary>
/// The bounded identity of a future offline documentation artifact. This is metadata only: it does
/// not read a file, open a connection, parse content or make an artifact eligible for retrieval.
/// </summary>
public sealed record OfflineDocumentationSnapshotManifest(
    string ProfileId,
    int ProfileVersion,
    string ProfileSha256,
    DocumentationLanguage Language,
    string LanguageVersion,
    string CanonicalUrl,
    string DocumentVersion,
    string ContentSha256,
    int ContentLength,
    string ContentType,
    DateTimeOffset RetrievedUtc,
    string ParserVersion,
    string ChunkerVersion,
    DocumentationFramework? Framework = null,
    string? FrameworkVersion = null)
{
    public const int MaximumMetadataBytes = 4_096;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>Writes only canonical, validated metadata; it does not persist or activate content.</summary>
    public static string Serialize(OfflineDocumentationSnapshotManifest value, DocumentationProfile profile,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(value);
        value.Require(profile, now);
        var bytes = CanonicalJson.Serialize(value);
        return bytes.Length > MaximumMetadataBytes
            ? throw new DomainException(ErrorCode.InvalidInput)
            : Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Reads exactly the canonical form and identity previously approved by the Host.</summary>
    public static OfflineDocumentationSnapshotManifest Read(string json, DocumentationProfile profile,
        DateTimeOffset now, string expectedDigest)
    {
        try
        {
            if (!Sha256Hex.IsValid(expectedDigest))
                throw new DomainException(ErrorCode.InvalidInput);

            var value = JsonSerializer.Deserialize<OfflineDocumentationSnapshotManifest>(json, Options)
                ?? throw new DomainException(ErrorCode.InvalidInput);
            if (Serialize(value, profile, now) != json || value.Digest(profile, now) != expectedDigest)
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

    public OfflineDocumentationSnapshotManifest Require(DocumentationProfile profile, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _ = profile.Require();
        if (!Sha256Hex.IsValid(ProfileSha256) || !Sha256Hex.IsValid(ContentSha256) ||
            !Enum.IsDefined(Language) || Language != profile.Language ||
            (Framework is null) != (FrameworkVersion is null) ||
            Framework != profile.Framework || FrameworkVersion != profile.FrameworkVersion ||
            ProfileId != profile.ProfileId || ProfileVersion != profile.ProfileVersion ||
            ProfileSha256 != profile.Digest() || !profile.Serves(Language, LanguageVersion) ||
            !DocumentationPath.IsCanonical(profile, LanguageVersion, CanonicalUrl) ||
            DocumentVersion is not { Length: > 0 and <= DocumentationVersion.MaximumLength } ||
            DocumentVersion.Trim() != DocumentVersion || DocumentVersion.Any(char.IsControl) ||
            (Framework is not null && DocumentVersion != FrameworkVersion) ||
            ContentLength is < 1 or > DocumentationProfile.LargestFetchBytes ||
            ContentLength > profile.MaximumFetchBytes || ContentType != profile.ContentType ||
            !DocumentationProfile.ContentTypes.Contains(ContentType, StringComparer.Ordinal) ||
            ParserVersion != profile.ParserVersion || ChunkerVersion != profile.ChunkerVersion ||
            RetrievedUtc < DocumentationSnapshot.EarliestRetrieval || RetrievedUtc > now ||
            RetrievedUtc.Offset != TimeSpan.Zero || RetrievedUtc.Ticks % TimeSpan.TicksPerSecond != 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (Framework is not null && Language != ProjectFrameworkTarget.LanguageFor(Framework.Value))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (Framework is not null)
        {
            new ProjectFrameworkTarget(Framework.Value, FrameworkVersion!).Require();
        }

        return this;
    }

    /// <summary>Stable identity for an artifact, independent of cache location or read status.</summary>
    public string Digest(DocumentationProfile profile, DateTimeOffset now)
    {
        Require(profile, now);
        return CanonicalJson.Hash(new
        {
            protocol = "codingassistant-offline-documentation-snapshot-manifest-v1",
            ProfileId,
            ProfileVersion,
            ProfileSha256,
            Language,
            LanguageVersion,
            CanonicalUrl,
            DocumentVersion,
            ContentSha256,
            ContentLength,
            ContentType,
            retrievedUtc = RetrievedUtc.ToUniversalTime().ToUnixTimeSeconds(),
            ParserVersion,
            ChunkerVersion,
            Framework,
            FrameworkVersion,
        }).Value;
    }
}
