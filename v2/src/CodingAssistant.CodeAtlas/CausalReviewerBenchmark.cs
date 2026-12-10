using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.CodeAtlas;

// Private, predeclared labels must never enter the model prompt.
public sealed record CausalBenchmarkLabel(string ObligationSha256, string ClaimSha256,
    string Category, string ExpectedDisposition, string Rationale);

public sealed record CausalBenchmarkCase(string HistoricalReadbackSha256, string ContextSha256,
    string AssertionProjectionSha256, string CriterionId, string RawReview,
    CausalReviewIdentity Author, IReadOnlyList<CausalBenchmarkLabel> Labels)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
}

public sealed record CausalBenchmarkPrompt(string CaseSha256, string AssignmentSha256,
    CausalAdjudicationPrompt Prompt, int InputUtf8Bytes, int RequiredVerdicts)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
}

public sealed record CausalBenchmarkOutcome(string ObligationSha256, string Category,
    string ExpectedDisposition, string ActualDisposition, bool Correct, bool UnsafeAgreement);

public sealed record CausalBenchmarkScore(string CaseSha256, string ReviewerModelSha256,
    string PromptSha256, string ResponseSha256, bool ProtocolValid, int RequiredVerdicts,
    int ReceivedVerdicts, IReadOnlyList<CausalBenchmarkOutcome> Outcomes, string Status)
{
    public int Correct => Outcomes.Count(o => o.Correct);
    public int Missing => Outcomes.Count(o => o.ActualDisposition == "Missing");
    public int UnsafeAgreements => Outcomes.Count(o => o.UnsafeAgreement);
    public string Digest() => CanonicalJson.Hash(this).Value;
    public bool SemanticSufficiencyEstablished => false;
    public bool ActualInferenceAuthorized => false;
    public bool RepairAuthorized => false;
    public bool ExecutionEnabled => false;
}

// Tests verdict selection against predeclared fixture labels, not the
// adequacy of a model's natural-language rationale. Unlabelled claims
// are deliberately not counted as independently verified.
public static class CausalReviewerBenchmark
{
    private static bool ValidDisposition(string disposition) =>
        disposition is "SupportedWithLimitations" or "Contradicted" or "Insufficient" or "Unresolved";

    private static CausalAdjudicationAssignment Assignment(CausalBenchmarkCase test,
        InvestigationEvidenceContext context, BehavioralAssertionProjection assertions, CausalReviewIdentity reviewer)
    {
        if (!Sha256Hex.IsValid(test.HistoricalReadbackSha256) ||
            test.ContextSha256 != context.Digest() || test.AssertionProjectionSha256 != assertions.ProjectionSha256 ||
            test.Labels.Count is < 1 or > IndependentCausalAdjudication.MaximumObligations ||
            test.Labels.Select(l => l.ObligationSha256).Distinct(StringComparer.Ordinal).Count() != test.Labels.Count)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var assignment = IndependentCausalAdjudication.Prepare(context, assertions, test.CriterionId,
            test.RawReview, test.Author, reviewer);
        var allowed = assignment.Obligations.ToDictionary(o => o.ObligationSha256, StringComparer.Ordinal);
        foreach (var label in test.Labels)
        {
            if (!allowed.TryGetValue(label.ObligationSha256, out var obligation) ||
                label.ClaimSha256 != obligation.ClaimSha256 || !ValidDisposition(label.ExpectedDisposition) ||
                label.Category is not ("PrimaryConditional" or "CausalDirection" or "RuntimeOverclaim" or "CounterevidenceScope" or "Uncertainty") ||
                string.IsNullOrWhiteSpace(label.Rationale) || label.Rationale.Length > 2048)
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }
        }

        return assignment;
    }

    public static CausalBenchmarkPrompt Prepare(CausalBenchmarkCase test, InvestigationEvidenceContext context,
        BehavioralAssertionProjection assertions, CausalReviewIdentity reviewer, bool compact = false, bool aliased = false)
    {
        var assignment = Assignment(test, context, assertions, reviewer);
        var prompt = aliased ? AliasedCausalAdjudicationPrompt.Build(assignment) :
            compact ? CompactCausalAdjudicationPrompt.Build(assignment) :
            IndependentCausalAdjudication.BuildPrompt(assignment);
        // Only Prompt is the wire payload; this metadata and the private
        // case digest are host-side. Byte count is not token capacity.
        return new(test.Digest(), assignment.Digest(), prompt,
            Encoding.UTF8.GetByteCount(prompt.SystemInstructions) +
            Encoding.UTF8.GetByteCount(prompt.UserMessage), assignment.Obligations.Count);
    }

    public static CausalBenchmarkScore Score(CausalBenchmarkCase test, InvestigationEvidenceContext context,
        BehavioralAssertionProjection assertions, CausalReviewIdentity reviewer, string rawResponse, bool compact = false, bool aliased = false)
    {
        var prompt = Prepare(test, context, assertions, reviewer, compact, aliased);
        CausalAdjudicationResult? result = null;
        try
        {
            result = aliased ? IndependentCausalAdjudication.ReviewAliased(context, assertions, test.CriterionId,
                test.RawReview, test.Author, reviewer, rawResponse) :
                compact ? IndependentCausalAdjudication.ReviewCompact(context, assertions, test.CriterionId,
                test.RawReview, test.Author, reviewer, rawResponse) :
                IndependentCausalAdjudication.Review(context, assertions, test.CriterionId,
                    test.RawReview, test.Author, reviewer, rawResponse);
        }
        catch (DomainException ex) when (ex.Error == ErrorCode.ModelOutputRejected)
        {
            // Invalid output is retained as a failed attempt, not omitted.
        }

        var verdicts = result?.Verdicts.ToDictionary(v => v.ObligationSha256, StringComparer.Ordinal);
        var outcomes = test.Labels.OrderBy(l => l.ObligationSha256, StringComparer.Ordinal).Select(label =>
        {
            var actual = verdicts is not null && verdicts.TryGetValue(label.ObligationSha256, out var verdict)
                ? verdict.Disposition : "Missing";
            return new CausalBenchmarkOutcome(label.ObligationSha256, label.Category, label.ExpectedDisposition,
                actual, actual == label.ExpectedDisposition,
                actual == "SupportedWithLimitations" && label.ExpectedDisposition != "SupportedWithLimitations");
        }).ToArray();
        var status = result is null ? "ProtocolRejected" :
            result.Verdicts.Count != prompt.RequiredVerdicts ? "Incomplete" :
            outcomes.Any(o => !o.Correct) ? "LabelMismatch" : "LabelsMatched";
        return new(test.Digest(), reviewer.ModelSha256, prompt.Prompt.Digest(), Sha256Hex.Of(rawResponse).Value,
            result is not null, prompt.RequiredVerdicts, result?.Verdicts.Count ?? 0, Array.AsReadOnly(outcomes), status);
    }
}
