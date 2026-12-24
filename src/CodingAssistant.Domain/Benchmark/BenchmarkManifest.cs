using System.Text.RegularExpressions;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Benchmark;

/// <summary>Which verification a criterion is judged by. The two are never interchangeable.</summary>
public enum BenchmarkTier
{
    /// <summary>Judged by reading the produced source alone. Not functional acceptance.</summary>
    SourceOnly = 0,

    /// <summary>Judged by running the produced application in a qualified profile.</summary>
    Behavioral = 1,
}

/// <summary>
/// The comparison arms this cohort may be run in. A is the accepted harness as it stands; B and C are
/// the improved harness at the same and at a larger bounded budget. The last pair is the documentation
/// ablation: the same harness, the same budget, with approved documentation available or suppressed.
/// Arms are a closed set because a pairing is only meaningful between arms that were declared.
/// </summary>
public enum BenchmarkArm
{
    Baseline = 0,
    Harness = 1,
    HarnessExtended = 2,
    DocumentationGrounded = 3,
    DocumentationSuppressed = 4,
}

/// <summary>
/// One publicly stated criterion. It holds what the case asks for and nothing about how it is judged:
/// the expected outputs, seeded defect answers and evaluator implementation are sealed elsewhere and
/// reach this manifest only as <see cref="BenchmarkCase.ExpectationsSha256"/>. An agent may be shown a
/// criterion; there is no field here that could leak an answer, which is a property the tests assert.
///
/// <paramref name="VerifierId"/> names the one independent evaluator whose result counts for it. Left
/// unset, the criterion has no accepted evaluator and is blocked by design: that is the state to be in
/// when a verifier does not exist yet, and it is never read as a pass.
/// </summary>
public sealed record BenchmarkCriterion(string CriterionId, string Statement, BenchmarkTier Tier,
    bool Mandatory = true, bool Protected = false, string? VerifierId = null);

/// <summary>
/// One case of the cohort: its criteria, the digest of its sealed expectations, and, when the case
/// starts from an existing application rather than from nothing, the digest of that frozen starting
/// artifact. The starting artifact is given to the agent, so its digest is public; the expectations
/// are not, so only their digest is here.
/// </summary>
public sealed record BenchmarkCase(string CaseId, string Family, string Title, string ExpectationsSha256,
    IReadOnlyList<BenchmarkCriterion> Criteria, string? StartingArtifactSha256 = null);

/// <summary>
/// The frozen cohort: which cases are in it, in which arms, how many paired repeats, and the ceilings
/// a run may not exceed. Freezing is the point of it. The digest covers every field, so a case, a
/// criterion, an arm or a budget that changes produces a different cohort rather than a quiet edit to
/// this one, and evidence bound to the old digest stops counting for the new.
/// </summary>
public sealed record BenchmarkCohort(string ManifestId, int Revision, string ModelDigest, int Repeats,
    int InferenceCallCeiling, int ElapsedSecondsCeiling, int TokenCeiling, int RepairAttemptCeiling,
    IReadOnlyList<BenchmarkArm> Arms, IReadOnlyList<BenchmarkCase> Cases)
{
    public const int MaximumCases = 64;
    public const int MaximumCriteria = 32;
    public const int MaximumRepeats = 16;
    public const int MaximumStatement = 400;
    public const int MaximumTitle = 120;

    private static readonly Regex Identifier = new("^[A-Za-z][A-Za-z0-9-]{1,31}$", RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    /// <summary>
    /// Refuses anything that is not a well-formed frozen cohort: an unsupported revision, an unknown
    /// arm, a duplicate or out-of-order identifier, a string over budget, a case with no mandatory
    /// criterion, or expectations that are not a digest. Deterministic, and no inference anywhere.
    /// </summary>
    public BenchmarkCohort Require()
    {
        if (!Identifier.IsMatch(ManifestId ?? "") || Revision < 1 || Repeats is < 1 or > MaximumRepeats ||
            InferenceCallCeiling < 1 || ElapsedSecondsCeiling < 1 || TokenCeiling < 1 ||
            RepairAttemptCeiling < 0 ||
            Cases is null or { Count: 0 } || Cases.Count > MaximumCases ||
            Arms is null or { Count: 0 } || Arms.Count > 5)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        _ = Sha256Hex.Parse(ModelDigest);
        if (Arms.Distinct().Count() != Arms.Count || Arms.Any(arm => !Enum.IsDefined(arm)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Cases)
        {
            RequireCase(entry);
            if (!ids.Add(entry.CaseId))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }
        }

        return this;
    }

    /// <summary>An evaluator identity: lowercase, hyphenated, as the trusted store records it.</summary>
    private static bool Slug(string value) =>
        value.Length is > 0 and <= 60 && !value.StartsWith('-') && !value.EndsWith('-') &&
        value.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '.');

    private static void RequireCase(BenchmarkCase entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!Identifier.IsMatch(entry.CaseId ?? "") || !Identifier.IsMatch(entry.Family ?? "") ||
            entry.Title is not { Length: > 0 } || entry.Title.Length > MaximumTitle ||
            entry.Criteria is null or { Count: 0 } || entry.Criteria.Count > MaximumCriteria)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        _ = Sha256Hex.Parse(entry.ExpectationsSha256);
        if (entry.StartingArtifactSha256 is { } artifact)
        {
            _ = Sha256Hex.Parse(artifact);
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var criterion in entry.Criteria)
        {
            if ((criterion.VerifierId is { } verifier && !Slug(verifier)) ||
                !Identifier.IsMatch(criterion.CriterionId ?? "") || !Enum.IsDefined(criterion.Tier) ||
                criterion.Statement is not { Length: > 0 } || criterion.Statement.Length > MaximumStatement ||
                !ids.Add(criterion.CriterionId!))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }
        }

        // A case with nothing mandatory could never fail, and a case that cannot fail measures nothing.
        if (!entry.Criteria.Any(criterion => criterion.Mandatory))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }

    /// <summary>
    /// The cohort's identity. Cases, criteria and arms are ordered canonically first, so a manifest
    /// written in another order is the same cohort, while a manifest that says something different is
    /// a different one. Evidence binds to this value and to <see cref="Revision"/> together.
    /// </summary>
    public string Digest() => CanonicalJson.Hash(new
    {
        protocol = "codingassistant-benchmark-cohort-v1",
        manifestId = Require().ManifestId,
        Revision,
        ModelDigest,
        Repeats,
        InferenceCallCeiling,
        ElapsedSecondsCeiling,
        TokenCeiling,
        RepairAttemptCeiling,
        arms = Arms.Select(arm => arm.ToString()).Order(StringComparer.Ordinal),
        cases = Cases.OrderBy(entry => entry.CaseId, StringComparer.Ordinal).Select(entry => new
        {
            entry.CaseId,
            entry.Family,
            entry.Title,
            entry.ExpectationsSha256,
            entry.StartingArtifactSha256,
            criteria = entry.Criteria.OrderBy(criterion => criterion.CriterionId, StringComparer.Ordinal)
                .Select(criterion => new
                {
                    criterion.CriterionId,
                    criterion.Statement,
                    tier = criterion.Tier.ToString(),
                    criterion.Mandatory,
                    criterion.Protected,
                    criterion.VerifierId,
                }),
        }),
    }).Value;

    /// <summary>The one case this id names, or a refusal. Never a near match.</summary>
    public BenchmarkCase Case(string caseId) =>
        Require().Cases.SingleOrDefault(entry => string.Equals(entry.CaseId, caseId, StringComparison.Ordinal))
            ?? throw new DomainException(ErrorCode.InvalidInput);
}
