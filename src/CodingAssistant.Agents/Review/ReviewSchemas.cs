using System.Text.Json;

namespace CodingAssistant.Agents.Review;

/// <summary>
/// Answer shapes of the two file reviews. Provider-side guidance only: LeadReviewContract and QaReviewContract still
/// validate every answer against the exact source and approved criteria. The provider cannot grant acceptance.
/// </summary>
internal static class ReviewSchemas
{
    internal static readonly JsonElement Lead = Object(new
    {
        disposition = Choice("Approved", "ApprovedWithRecommendations", "ChangesRequested", "ClarificationRequested", "InsufficientEvidence"),
        summary = Text(12, 1600),
        findings = List(0, 6, Object(new
        {
            severity = Choice("Critical", "Major", "Minor", "Advisory"),
            category = Choice("Architecture", "Security", "Correctness", "Maintainability", "Performance", "Testability"),
            path = new { type = "string" },
            line = new { type = "integer", minimum = 1 },
            evidence = Text(1, 500),
            impact = Text(8, 500),
            resolution = Text(8, 500),
            verification = Text(8, 500),
        })),
    });

    /// <summary>Only the approved plan's criterion IDs can be named; a finding may also name none.</summary>
    internal static JsonElement Qa(IEnumerable<string> criterionIds)
    {
        string?[] ids = [.. criterionIds];
        var criterion = Choice(ids);
        return Object(new
        {
            summary = Text(16, 1600),
            findings = List(0, 6, Object(new
            {
                severity = Choice("Critical", "Major", "Minor"),
                requirement = Text(8, 260),
                evidence = Text(12, 500),
                recommendation = Text(12, 500),
                criterionId = Choice([.. ids, null]),
                sourceExcerpt = new { anyOf = new object[] { Text(8, 240), new { type = "null" } } },
            })),
            manualChecks = List(1, 6, Text(12, 350)),
            implementationEvidence = List(0, 4, Object(new
            {
                criterionId = criterion,
                sourceExcerpt = Text(8, 240),
                explanation = Text(12, 240),
            })),
            crossFileObservations = List(0, 3, Object(new
            {
                criterionId = criterion,
                causePath = new { type = "string" },
                causeExcerpt = Text(8, 240),
                explanation = Text(12, 240),
            })),
        });
    }

    /// <summary>Every property is required and no other is allowed.</summary>
    private static JsonElement Object(object properties)
    {
        var fields = JsonSerializer.SerializeToElement(properties);
        return JsonSerializer.SerializeToElement(new
        {
            type = "object",
            additionalProperties = false,
            required = fields.EnumerateObject().Select(p => p.Name),
            properties = fields,
        });
    }

    private static object Choice(params string?[] values) => new { @enum = values };

    private static object Text(int minimum, int maximum) => new { type = "string", minLength = minimum, maxLength = maximum };

    private static object List(int minimum, int maximum, object items) => new { type = "array", minItems = minimum, maxItems = maximum, items };
}
