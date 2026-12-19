using System.Text;
using System.Text.Json;

namespace CodingAssistant.Agents.Ollama;

/// <summary>Closed native wire vocabulary. Not an authorization or tool execution service.</summary>
internal static class OllamaNativeToolContract
{
    internal static string? ArgumentName(string name) => name switch
    {
        "atlas_find_symbols" => "query",
        "atlas_get_relationships" or "atlas_source_excerpt" => "symbolId",
        _ => null,
    };

    internal static string Operation(string name) => name switch
    {
        "atlas_find_symbols" => "atlas.find_symbols",
        "atlas_get_relationships" => "atlas.get_relationships",
        "atlas_source_excerpt" => "atlas.source_excerpt",
        _ => throw OllamaNativeRound.Rejected(),
    };

    internal static object[] Definitions() =>
    [
        Definition("atlas_find_symbols", "Find up to 12 declared symbols in the admitted saved source.", "query"),
        Definition("atlas_get_relationships", "Read up to 16 static relationships for an admitted symbol.", "symbolId"),
        Definition("atlas_source_excerpt", "Read up to six lines of admitted saved source for a symbol.", "symbolId"),
    ];

    private static object Definition(string name, string description, string key) => new
    {
        type = "function",
        function = new
        {
            name,
            description,
            parameters = new
            {
                type = "object",
                required = new[] { key },
                additionalProperties = false,
                properties = new Dictionary<string, object>
                {
                    [key] = new { type = "string", minLength = 1, maxLength = 80 },
                },
            },
        },
    };

    internal static object Encode(OllamaNativeCall call)
    {
        if (ArgumentName(call.Name) != call.ArgumentName || string.IsNullOrWhiteSpace(call.Argument) ||
            call.Argument.Length > 80 || call.Argument.Any(char.IsControl) ||
            call.ProviderIndex is not (null or 0))
        {
            throw OllamaNativeRound.Rejected();
        }

        var function = new Dictionary<string, object>
        {
            ["name"] = call.Name,
            ["arguments"] = new Dictionary<string, string> { [call.ArgumentName] = call.Argument },
        };
        if (call.ProviderIndex is { } index)
        {
            function["index"] = index;
        }

        var encoded = new { type = "function", function };
        if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(encoded)) > OllamaNativeRound.MaximumCallBytes)
        {
            throw OllamaNativeRound.Rejected();
        }

        return encoded;
    }
}
