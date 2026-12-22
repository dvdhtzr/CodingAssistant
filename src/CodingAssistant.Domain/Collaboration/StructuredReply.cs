using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>
/// Reads one JSON object from a local model reply. Only presentation is forgiven: one code fence around the
/// object, and the letter case of names. Any other text is rejected, because it can reverse the meaning: "I decline;
/// a request would have been {...}" is not a request. Unknown, repeated or mistyped fields are rejected too, and
/// the caller still validates every value.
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
        var json = WithoutFence(reply.Trim());
        if (!json.StartsWith('{'))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = maxDepth });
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

    /// <summary>Removes one complete Markdown code fence, with or without a language name after the opening marks.</summary>
    private static string WithoutFence(string reply)
    {
        const string fence = "```";
        if (reply.Length < 2 * fence.Length || !reply.StartsWith(fence, StringComparison.Ordinal) ||
            !reply.EndsWith(fence, StringComparison.Ordinal))
        {
            return reply;
        }

        return reply.AsSpan()[fence.Length..^fence.Length]
            .TrimStart("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ").Trim().ToString();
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
