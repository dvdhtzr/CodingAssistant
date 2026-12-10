using System.Text;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.CodeAtlas;

public sealed record CausalReviewerBudgetEstimate(int PromptUtf8Bytes, int SchemaUtf8Bytes,
    int ExampleResponseUtf8Bytes, int RequiredVerdicts, int EstimatedInputTokens,
    int EstimatedOutputTokens, int ReasoningReserveTokens, int FramingReserveTokens,
    int PlanningContextTokens, long? AdvertisedContextTokens, string Status)
{
    public bool TokenBudgetQualified => false;
    public bool ActualInferenceAuthorized => false;
}

// Screening heuristic, not a tokenizer, context allocation measurement or
// authorization. Hash-rich JSON can tokenize poorly; reasoning can exceed
// the provisional reserve. Never use these numbers for actual admission.
public static class CausalReviewerBudget
{
    public const int ReasoningReserveTokens = 4096;
    public const int FramingReserveTokens = 1024;
    public const int ExampleRationaleChars = 160;
    public const int BytesPerEstimatedToken = 2;

    public static CausalReviewerBudgetEstimate Estimate(CausalAdjudicationAssignment assignment,
        long? advertisedContextTokens, bool compact = false, bool aliased = false)
    {
        if (advertisedContextTokens is <= 0 || assignment.Obligations.Count == 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var prompt = aliased ? AliasedCausalAdjudicationPrompt.Build(assignment) :
            compact ? CompactCausalAdjudicationPrompt.Build(assignment) :
            IndependentCausalAdjudication.BuildPrompt(assignment);
        var promptBytes = Encoding.UTF8.GetByteCount(prompt.SystemInstructions) +
            Encoding.UTF8.GetByteCount(prompt.UserMessage);
        var schemaBytes = CanonicalJson.Serialize(aliased ? AliasedCausalAdjudicationPrompt.ResponseSchema : IndependentCausalAdjudication.ResponseSchema).Length;
        // Uniform synthetic payload independent of expected verdicts. One
        // example rationale per obligation; all available evidence IDs.
        var example = aliased ? AliasedCausalAdjudicationPrompt.ExampleResponse(assignment, prompt, ExampleRationaleChars) :
            CanonicalJson.Serialize(new
        {
            assignmentSha256 = assignment.Digest(),
            promptSha256 = prompt.Digest(),
            verdicts = assignment.Obligations.Select(o => new
            {
                obligationSha256 = o.ObligationSha256,
                claimSha256 = o.ClaimSha256,
                disposition = "SupportedWithLimitations",
                rationale = new string('x', ExampleRationaleChars),
                evidenceIds = o.EvidenceIds,
            }).ToArray(),
        });
        var input = (promptBytes + schemaBytes + BytesPerEstimatedToken - 1) / BytesPerEstimatedToken;
        var output = (example.Length + BytesPerEstimatedToken - 1) / BytesPerEstimatedToken;
        var total = input + output + ReasoningReserveTokens + FramingReserveTokens;
        var status = advertisedContextTokens is null ? "UnknownAdvertisedContext" :
            total > advertisedContextTokens ? "ExceedsAdvertisedContextEstimate" : "WithinAdvertisedContextEstimate";
        return new(promptBytes, schemaBytes, example.Length, assignment.Obligations.Count, input, output,
            ReasoningReserveTokens, FramingReserveTokens, total, advertisedContextTokens, status);
    }
}
