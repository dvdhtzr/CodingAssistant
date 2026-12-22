namespace CodingAssistant.Agents.Ollama;

public sealed partial class OllamaChatClient
{
    // Provider-side shape guidance only; LeadReviewContract still validates every response against the exact file.
    private static readonly object LeadFileSchema = new
    {
        type = "object",
        additionalProperties = false,
        required = new[] { "disposition", "summary", "findings" },
        properties = new
        {
            disposition = new
            {
                type = "string",
                @enum = new[] { "Approved", "ApprovedWithRecommendations", "ChangesRequested", "ClarificationRequested", "InsufficientEvidence" },
            },
            summary = QaText(12, 1600),
            findings = QaArray(0, 6, new
            {
                type = "object",
                additionalProperties = false,
                required = new[] { "severity", "category", "path", "line", "evidence", "impact", "resolution", "verification" },
                properties = new
                {
                    severity = new { type = "string", @enum = new[] { "Critical", "Major", "Minor", "Advisory" } },
                    category = new
                    {
                        type = "string",
                        @enum = new[] { "Architecture", "Security", "Correctness", "Maintainability", "Performance", "Testability" },
                    },
                    path = new { type = "string" },
                    line = new { type = "integer", minimum = 1 },
                    evidence = QaText(1, 500),
                    impact = QaText(8, 500),
                    resolution = QaText(8, 500),
                    verification = QaText(8, 500),
                },
            }),
        },
    };
}
