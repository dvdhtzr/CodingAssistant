namespace CodingAssistant.Application.Agents;

// Separate from the historical D12.3 selection-only wire contract.
// This schema has no provider dispatch, admission or promotion authority.
public static class StructuredCausalReviewContract
{
    public const int MaximumItems = 128;
    public const int MaximumRationaleLength = 2048;
    public const int MaximumResponseBytes = 262144;

    public static string[] Classifications =>
        ["PrimaryDefectCandidate", "ConditionalDefectCandidate", "IndependentDefectCandidate", "SupportingObservation"];

    public static string[] HypothesisDispositions => ["SupportedHypothesis", "Unresolved"];

    public static string[] CounterevidenceDispositions => ["RefutesMissingLiteralDeclarationOnly", "UnresolvedApplicability"];

    private static object Id => new { type = "string", pattern = "^[a-f0-9]{64}$" };
    private static object Rationale => new { type = "string", minLength = 1, maxLength = MaximumRationaleLength };
    private static object Evidence => new { type = "array", items = Id, minItems = 1, maxItems = MaximumItems, uniqueItems = true };

    private static object Choice(string[] values) => new { type = "string", @enum = values };

    private static object ArrayOf(object properties, string[] required) => new
    {
        type = "array",
        maxItems = MaximumItems,
        items = new { type = "object", properties, required, additionalProperties = false },
    };

    public static object ResponseSchema => new
    {
        type = "object",
        properties = new
        {
            snapshotSha256 = Id,
            nodes = ArrayOf(new
            {
                observationSha256 = Id,
                classification = Choice(Classifications),
                disposition = Choice(HypothesisDispositions),
                explanation = Rationale,
                evidenceIds = Evidence,
            }, ["observationSha256", "classification", "disposition", "explanation", "evidenceIds"]),
            relationships = ArrayOf(new
            {
                edgeSha256 = Id,
                causeObservationSha256 = Id,
                effectObservationSha256 = Id,
                relationship = Rationale,
                condition = Rationale,
                disposition = Choice(HypothesisDispositions),
                causeExplanation = Rationale,
                effectExplanation = Rationale,
                evidenceIds = Evidence,
            }, ["edgeSha256", "causeObservationSha256", "effectObservationSha256", "relationship",
                "condition", "disposition", "causeExplanation", "effectExplanation", "evidenceIds"]),
            counterevidence = ArrayOf(new
            {
                observationSha256 = Id,
                disposition = Choice(CounterevidenceDispositions),
                explanation = Rationale,
                remainingUncertainty = Rationale,
                evidenceIds = Evidence,
            }, ["observationSha256", "disposition", "explanation", "remainingUncertainty", "evidenceIds"]),
        },
        required = new[] { "snapshotSha256", "nodes", "relationships", "counterevidence" },
        additionalProperties = false,
    };
}
