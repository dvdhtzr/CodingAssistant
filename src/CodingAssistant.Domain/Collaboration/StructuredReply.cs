using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>
/// Reads one JSON object from a local model reply. Only presentation is forgiven: text or a code fence around
/// the object, and the letter case of names. Unknown, repeated or mistyped fields are still rejected, and the
/// caller still validates every value.
/// </summary>
internal static class StructuredReply
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static T Read<T>(string reply, int maxDepth)
        where T : class
    {
        // The outermost braces must enclose exactly one object. Two objects, or prose that contains braces,
        // do not parse, so an ambiguous reply is rejected instead of guessed at.
        var start = reply.IndexOf('{', StringComparison.Ordinal);
        var end = reply.LastIndexOf('}');
        if (start < 0 || end < start)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        try
        {
            using var document = JsonDocument.Parse(reply.AsMemory(start, end - start + 1), new JsonDocumentOptions { MaxDepth = maxDepth });
            var names = document.RootElement.EnumerateObject().Select(member => member.Name).ToArray();
            if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            return document.RootElement.Deserialize<T>(Options) ?? throw new DomainException(ErrorCode.ModelOutputRejected);
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }
    }

    /// <summary>
    /// Returns the allowed name that differs from <paramref name="value"/> only in letter case, spaces, hyphens
    /// or underscores ("Product Owner" is ProductOwner). Any other value is returned unchanged for validation to refuse.
    /// </summary>
    internal static string? Name(string? value, IEnumerable<string> allowed)
    {
        if (value is null)
        {
            return null;
        }

        var compact = Compact(value);
        return allowed.FirstOrDefault(name => string.Equals(name, compact, StringComparison.OrdinalIgnoreCase)) ?? value;
    }

    private static string Compact(string value) => string.Concat(value.Where(c => c is not (' ' or '-' or '_')));
}
