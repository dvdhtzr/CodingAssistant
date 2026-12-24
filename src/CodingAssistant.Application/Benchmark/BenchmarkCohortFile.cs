using System.Text.Json;
using System.Text.Json.Serialization;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Benchmark;

/// <summary>
/// Reads a frozen cohort from the text it was reviewed as. A manifest is inert structured input: this
/// deserializes and validates it, and does nothing else. It runs no script, resolves no path, opens no
/// file and reaches no network, and there is deliberately no method here that can open a case's sealed
/// expectations — this layer is given their bytes to check a digest against, or nothing at all.
/// </summary>
public static class BenchmarkCohortFile
{
    /// <summary>The only manifest schema this application accepts. A later one is refused, not guessed.</summary>
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNameCaseInsensitive = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowOutOfOrderMetadataProperties = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    /// <summary>
    /// The cohort this text describes, or a refusal. Unknown properties, a duplicate property, a
    /// comment, a trailing comma, an unsupported schema version, an arm or tier spelled as a number
    /// and anything the cohort rules reject are all refused deterministically.
    /// </summary>
    public static BenchmarkCohort Read(string? json)
    {
        if (json is not { Length: > 0 } || json.Length > 262_144)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        Document file;
        try
        {
            file = JsonSerializer.Deserialize<Document>(json, Strict)
                ?? throw new DomainException(ErrorCode.InvalidInput);
        }
        catch (JsonException exception)
        {
            throw new DomainException(ErrorCode.InvalidInput, exception);
        }

        if (file.SchemaVersion != SchemaVersion)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new BenchmarkCohort(file.ManifestId ?? "", file.Revision, file.ModelDigest ?? "", file.Repeats,
            file.InferenceCallCeiling, file.ElapsedSecondsCeiling, file.TokenCeiling, file.RepairAttemptCeiling,
            file.Arms ?? [], [.. (file.Cases ?? []).Select(Case)]).Require();
    }

    /// <summary>
    /// True when this text is the sealed expectations this case was frozen against. The caller supplies
    /// the text; nothing here can find it, and the content is never returned, logged or compared field
    /// by field. It is a digest check and that is all it is.
    /// </summary>
    public static bool Sealed(BenchmarkCase subject, string? expectations)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return expectations is { Length: > 0 } &&
            string.Equals(Digest(expectations), subject.ExpectationsSha256, StringComparison.Ordinal);
    }

    /// <summary>
    /// True when these files are the frozen starting artifact the case was reviewed against. Files are
    /// named by their path within the artifact; order does not matter, content and naming do.
    /// </summary>
    public static bool Starts(BenchmarkCase subject, IReadOnlyList<(string Path, string Text)> files)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(files);
        return subject.StartingArtifactSha256 is { } expected && files.Count > 0 &&
            string.Equals(Artifact(files), expected, StringComparison.Ordinal);
    }

    /// <summary>
    /// The digest of one frozen text file: its content with line endings normalized to a single
    /// newline. Normalizing is what makes the digest the same on a checkout that uses CRLF, and it is
    /// the only canonical form these digests are ever computed over.
    /// </summary>
    public static string Digest(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Sha256Hex.Of(text.Replace("\r\n", "\n", StringComparison.Ordinal)).Value;
    }

    /// <summary>
    /// The digest of a whole artifact: each file's path and canonical content, in path order, so that
    /// a renamed, added or removed file is a different artifact and not a quiet edit to this one.
    /// </summary>
    public static string Artifact(IReadOnlyList<(string Path, string Text)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return CanonicalJson.Hash(new
        {
            protocol = "codingassistant-benchmark-artifact-v1",
            files = files.OrderBy(file => file.Path, StringComparer.Ordinal)
                .Select(file => new { path = file.Path, sha256 = Digest(file.Text) }),
        }).Value;
    }

    private static BenchmarkCase Case(CaseDocument entry) => new(entry.CaseId ?? "", entry.Family ?? "",
        entry.Title ?? "", entry.ExpectationsSha256 ?? "",
        [.. (entry.Criteria ?? []).Select(criterion => new BenchmarkCriterion(criterion.CriterionId ?? "",
            criterion.Statement ?? "", criterion.Tier, criterion.Mandatory, criterion.Protected,
            criterion.VerifierId))], entry.StartingArtifactSha256);

    private sealed record Document(int SchemaVersion, string? ManifestId, int Revision, string? ModelDigest,
        int Repeats, int InferenceCallCeiling, int ElapsedSecondsCeiling, int TokenCeiling,
        int RepairAttemptCeiling, IReadOnlyList<BenchmarkArm>? Arms, IReadOnlyList<CaseDocument>? Cases);

    private sealed record CaseDocument(string? CaseId, string? Family, string? Title, string? ExpectationsSha256,
        IReadOnlyList<CriterionDocument>? Criteria, string? StartingArtifactSha256);

    private sealed record CriterionDocument(string? CriterionId, string? Statement, BenchmarkTier Tier,
        bool Mandatory, bool Protected, string? VerifierId);
}
