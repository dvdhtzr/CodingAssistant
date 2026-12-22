using System.Text.Json;

namespace CodingAssistant.Agents;

/// <summary>
/// Building blocks for the answer shape a single call may ask the provider for. Guidance only: every contract still
/// validates the whole answer itself, and the provider cannot grant acceptance.
/// </summary>
internal static class AnswerSchema
{
    /// <summary>Every property is required and no other is allowed.</summary>
    internal static JsonElement Object(object properties)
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

    internal static object Choice(params string?[] values) => new { @enum = values };

    internal static object Text(int minimum, int maximum) => new { type = "string", minLength = minimum, maxLength = maximum };

    internal static object List(int minimum, int maximum, object items) => new { type = "array", minItems = minimum, maxItems = maximum, items };
}
