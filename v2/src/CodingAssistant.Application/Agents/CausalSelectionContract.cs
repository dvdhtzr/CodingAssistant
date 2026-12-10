namespace CodingAssistant.Application.Agents;

/// <summary>Shared provider wire schema for evidence selection only. No admission or semantic authority.</summary>
public static class CausalSelectionContract
{
    public static object ResponseSchema => new
    {
        type = "object",
        properties = new
        {
            decision = new { type = "string", @enum = new[] { "ReviewCandidates", "Unresolved" } },
            selectedIds = new { type = "array", items = new { type = "string", pattern = "^[a-f0-9]{64}$" }, maxItems = 128, uniqueItems = true },
            consideredCounterevidenceIds = new { type = "array", items = new { type = "string", pattern = "^[a-f0-9]{64}$" }, maxItems = 128, uniqueItems = true },
        },
        required = new[] { "decision", "selectedIds", "consideredCounterevidenceIds" },
        additionalProperties = false,
    };
}
