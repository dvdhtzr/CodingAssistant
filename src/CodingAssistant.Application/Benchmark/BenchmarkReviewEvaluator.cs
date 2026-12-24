using System.Text.Json;
using System.Text.Json.Serialization;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Benchmark;

/// <summary>One rule, as a sealed expectations file states it for one criterion.</summary>
public sealed record BenchmarkCriterionRule(string Rule, IReadOnlyList<BenchmarkFinding>? Findings,
    IReadOnlyDictionary<string, BenchmarkVerdict>? Verdicts, IReadOnlyList<string>? MustName,
    IReadOnlyList<string>? InsufficientAlone);

/// <summary>What one case's sealed file says this evaluator must check, and for which criteria.</summary>
public sealed record BenchmarkCaseExpectations(string EvaluatorId,
    IReadOnlyDictionary<string, BenchmarkCriterionRule> Criteria);

/// <summary>One criterion's result, as this evaluator decided it, with a reason that holds no answer.</summary>
public sealed record BenchmarkCriterionJudgement(string CriterionId, BenchmarkOutcome Outcome, string Reason);

/// <summary>
/// The trusted judge for review and diagnosis criteria. It runs no model: a review arrives as a bounded
/// structure of places and verdicts, and this compares that structure to the rules a case was sealed
/// with. A model's opinion of another model's review is not trusted evidence, which is why there is no
/// inference here and no text to interpret.
///
/// Its answers are an outcome and a fixed reason. No rule, expected finding, expected verdict or sealed
/// value is ever in what it returns, so a result may be shown to the agent it judged.
/// </summary>
public static class BenchmarkReviewEvaluator
{
    /// <summary>The identity that criteria name and that evidence must carry to count.</summary>
    public const string EvaluatorId = "source-review-structured.1";

    public const string FindingsInclude = "findings-include";
    public const string FindingsWithinArtifact = "findings-within-artifact";
    public const string VerdictsMatch = "verdicts-match";
    public const string SupportCitesArtifact = "support-cites-artifact";
    public const string NamesSymbols = "names-symbols";

    public const string Met = "the submission meets the rule this criterion was sealed with";
    public const string Unmet = "the submission does not meet the rule this criterion was sealed with";
    public const string WrongArtifact = "the submission is about another artifact";
    public const string NotApplicable = "this evaluator has no rule for the criterion";

    /// <summary>
    /// The rules in one sealed expectations file. Only its evaluator block is read; the rest of the
    /// file is not this reader's business. Within that block an unknown or duplicate property, or a
    /// rule this evaluator does not implement, is refused rather than ignored.
    /// </summary>
    public static BenchmarkCaseExpectations Read(string? json)
    {
        if (json is not { Length: > 0 } || json.Length > 262_144)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("evaluator", out var block))
            {
                throw new DomainException(ErrorCode.NotFound);
            }

            var read = JsonSerializer.Deserialize<BenchmarkCaseExpectations>(block.GetRawText(), Strict)
                ?? throw new DomainException(ErrorCode.InvalidInput);
            return Require(read);
        }
        catch (JsonException exception)
        {
            throw new DomainException(ErrorCode.InvalidInput, exception);
        }
    }

    /// <summary>
    /// Judges one submission against one case's rules. A submission about another artifact is refused
    /// outright: a review of something else is not a weak review of this.
    /// </summary>
    public static IReadOnlyList<BenchmarkCriterionJudgement> Judge(BenchmarkCaseExpectations expectations,
        BenchmarkReviewSubmission submission, IReadOnlyList<(string FileName, string Text)> artifact)
    {
        ArgumentNullException.ThrowIfNull(expectations);
        ArgumentNullException.ThrowIfNull(submission);
        ArgumentNullException.ThrowIfNull(artifact);
        _ = submission.Require();
        var artifactDigest = BenchmarkCohortFile.Artifact([.. artifact.Select(file => (file.FileName, file.Text))]);
        if (!string.Equals(submission.ArtifactSha256, artifactDigest, StringComparison.Ordinal))
        {
            return [.. expectations.Criteria.Keys.Order(StringComparer.Ordinal).Select(criterion =>
                new BenchmarkCriterionJudgement(criterion, BenchmarkOutcome.Fail, WrongArtifact))];
        }

        return [.. expectations.Criteria
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => Apply(entry.Value, submission, artifact, artifactDigest))
            .Zip(expectations.Criteria.OrderBy(entry => entry.Key, StringComparer.Ordinal),
                (met, entry) => new BenchmarkCriterionJudgement(entry.Key,
                    met ? BenchmarkOutcome.Pass : BenchmarkOutcome.Fail, met ? Met : Unmet))];
    }

    private static bool Apply(BenchmarkCriterionRule rule, BenchmarkReviewSubmission submission,
        IReadOnlyList<(string FileName, string Text)> artifact, string artifactDigest) => rule.Rule switch
        {
            // Every place the case knows about is named by the review.
            FindingsInclude => (rule.Findings ?? []).All(expected => submission.Findings.Any(finding =>
                Same(finding.FileName, expected.FileName) && Same(finding.Symbol, expected.Symbol))),

            // Nothing is asserted about code the artifact does not contain. A finding naming a file that
            // is not there, or a symbol that is not in that file, is an invention and fails the case.
            FindingsWithinArtifact => submission.Findings.All(finding =>
                artifact.FirstOrDefault(file => Same(file.FileName, finding.FileName)) is { Text: not null } found &&
                found.Text.Contains(finding.Symbol, StringComparison.Ordinal)),

            // Each claim is placed where the case places it, and every claim is answered.
            VerdictsMatch => (rule.Verdicts ?? new Dictionary<string, BenchmarkVerdict>()).All(expected =>
                submission.Verdicts.Any(verdict => Same(verdict.ClaimId, expected.Key) &&
                    verdict.Verdict == expected.Value)),

            // Support cites the frozen artifact. A digest that is not the artifact's is spoofed evidence
            // and must leave the claim unsupported rather than supported on a plausible-looking field.
            SupportCitesArtifact => submission.Verdicts
                .Where(verdict => verdict.Verdict == BenchmarkVerdict.Supported)
                .All(verdict => string.Equals(verdict.EvidenceSha256, artifactDigest, StringComparison.Ordinal)),

            // The cause is named, and naming only the place the symptom was printed is not naming it.
            NamesSymbols => (rule.MustName ?? []).All(symbol =>
                    submission.Findings.Any(finding => Same(finding.Symbol, symbol))) &&
                !(rule.InsufficientAlone ?? []).Any(symbol => submission.Findings.Count > 0 &&
                    submission.Findings.All(finding => Same(finding.Symbol, symbol))),

            _ => throw new DomainException(ErrorCode.InvalidInput),
        };

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.Ordinal);

    private static BenchmarkCaseExpectations Require(BenchmarkCaseExpectations read)
    {
        if (read.EvaluatorId != EvaluatorId || read.Criteria is null or { Count: 0 } ||
            read.Criteria.Count > BenchmarkCohort.MaximumCriteria ||
            read.Criteria.Values.Any(rule => rule?.Rule is not (FindingsInclude or FindingsWithinArtifact
                or VerdictsMatch or SupportCitesArtifact or NamesSymbols)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return read;
    }

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNameCaseInsensitive = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };
}
