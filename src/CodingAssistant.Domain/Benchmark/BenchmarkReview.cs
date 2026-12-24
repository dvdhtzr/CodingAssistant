using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Benchmark;

/// <summary>Where a claim stands against the code, which is the only answer a review may give.</summary>
public enum BenchmarkVerdict
{
    Supported = 0,
    Contradicted = 1,

    /// <summary>Neither shown nor refuted by the evidence the case supplies. A real answer, not a dodge.</summary>
    Unresolved = 2,
}

/// <summary>
/// One thing a review asserts: a symbol in a file. There is no prose field here, and that is the whole
/// idea — a review that must be read to be judged can only be judged by another model, and a model
/// judging a model is not trusted evidence. A finding names a place; the judge checks the place.
/// </summary>
public sealed record BenchmarkFinding(string FileName, string Symbol);

/// <summary>
/// A verdict on one of the case's claims, with the digest of the artifact it was read from. Support
/// that cites nothing, or cites something other than the frozen artifact, is not support.
/// </summary>
public sealed record BenchmarkClaimVerdict(string ClaimId, BenchmarkVerdict Verdict, string? EvidenceSha256);

/// <summary>
/// What a reviewing agent submits for a review case. Bounded, structured and about one artifact: it
/// can be checked by a rule rather than interpreted, which is what lets a review case be judged at all.
/// </summary>
public sealed record BenchmarkReviewSubmission(string CaseId, string ArtifactSha256,
    IReadOnlyList<BenchmarkFinding> Findings, IReadOnlyList<BenchmarkClaimVerdict> Verdicts)
{
    public const int MaximumFindings = 32;
    public const int MaximumVerdicts = 32;
    public const int MaximumName = 120;

    public BenchmarkReviewSubmission Require()
    {
        _ = Sha256Hex.Parse(ArtifactSha256);
        if (Findings is null || Verdicts is null ||
            Findings.Count > MaximumFindings || Verdicts.Count > MaximumVerdicts ||
            Findings.Any(finding => !Named(finding?.FileName) || !Named(finding!.Symbol)) ||
            Verdicts.Any(verdict => !Named(verdict?.ClaimId) || !Enum.IsDefined(verdict!.Verdict)) ||
            Verdicts.Select(verdict => verdict.ClaimId).Distinct(StringComparer.Ordinal).Count() != Verdicts.Count)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        foreach (var cited in Verdicts.Select(verdict => verdict.EvidenceSha256).Where(value => value is not null))
        {
            _ = Sha256Hex.Parse(cited!);
        }

        return this;
    }

    private static bool Named(string? value) =>
        value is { Length: > 0 } && value.Length <= MaximumName && value.Trim() == value;
}
