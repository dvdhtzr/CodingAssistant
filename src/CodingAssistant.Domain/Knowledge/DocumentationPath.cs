namespace CodingAssistant.Domain.Knowledge;

/// <summary>
/// The address rules for documentation. A URL is reduced to one canonical form, or refused. Nothing
/// here fetches anything: these are the shapes a fetcher would later be allowed to ask for, and the
/// shape a snapshot records. No aliasing is invented — two different paths stay two addresses.
/// </summary>
public static class DocumentationPath
{
    public const int MaximumUrlLength = 300;
    public const int MaximumPathLength = 200;

    /// <summary>A prefix starts and ends with a slash and names at least one segment.</summary>
    public static bool IsValidPrefix(string? prefix) =>
        prefix is { Length: >= 3 } && prefix.Length <= MaximumPathLength &&
        prefix.StartsWith('/') && prefix.EndsWith('/') && Segments(prefix) is { Count: >= 1 };

    /// <summary>
    /// The canonical URL for a page of this profile at this language version, or a refusal. The scheme
    /// is https, there is no user information, port, query or fragment, the host is exactly the
    /// profile's, the version segment is exactly the one that version implies, and the remaining path
    /// is under one of the profile's prefixes.
    /// </summary>
    public static string Canonical(DocumentationProfile profile, string? version, string? url)
    {
        ArgumentNullException.ThrowIfNull(profile);
        // The version is checked even when it does not appear in the path, so that a snapshot can
        // never claim a version this profile does not serve.
        _ = profile.Require().RequireServed(version);
        var segment = profile.Segment(version);
        if (url is not { Length: > 0 } || url.Length > MaximumUrlLength ||
            !Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
            parsed.Scheme != Uri.UriSchemeHttps || !parsed.IsDefaultPort ||
            !string.IsNullOrEmpty(parsed.UserInfo) || !string.IsNullOrEmpty(parsed.Query) ||
            !string.IsNullOrEmpty(parsed.Fragment) || parsed.HostNameType != UriHostNameType.Dns ||
            !string.Equals(parsed.Host, profile.Host, StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException(ErrorCode.InvalidProfile);
        }

        // The path as written, not as the parser may have unescaped it: a page that needs escaping is refused.
        var path = parsed.GetComponents(UriComponents.Path, UriFormat.UriEscaped);
        path = path.StartsWith('/') ? path : "/" + path;
        var parts = Segments(path);
        if (path.Length > MaximumPathLength || parts is null || parts.Count == 0)
        {
            throw new DomainException(ErrorCode.InvalidProfile);
        }

        var below = path;
        if (segment is not null)
        {
            if (!string.Equals(parts[0], segment, StringComparison.Ordinal))
            {
                throw new DomainException(ErrorCode.InvalidVersion);
            }

            below = path[(segment.Length + 1)..];
            below = below.StartsWith('/') ? below : "/" + below;
        }

        if (!profile.PathPrefixes.Any(prefix => below.StartsWith(prefix, StringComparison.Ordinal)))
        {
            throw new DomainException(ErrorCode.InvalidProfile);
        }

        return "https://" + profile.Host + path;
    }

    /// <summary>True when the URL is already exactly its own canonical form.</summary>
    public static bool IsCanonical(DocumentationProfile profile, string? version, string? url)
    {
        try
        {
            return Canonical(profile, version, url) == url;
        }
        catch (DomainException)
        {
            return false;
        }
    }

    /// <summary>
    /// The path's segments, or null when it holds anything a documentation address must not: a dot
    /// segment, an empty segment, an escape, a backslash or a character outside the allowed set.
    /// </summary>
    private static IReadOnlyList<string>? Segments(string path)
    {
        if (!path.StartsWith('/') || path.Contains("//", StringComparison.Ordinal) ||
            path.Contains('%', StringComparison.Ordinal) || path.Contains('\\', StringComparison.Ordinal))
        {
            return null;
        }

        var segments = new List<string>();
        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0)
            {
                // Only the leading slash and an optional trailing slash produce an empty segment.
                continue;
            }

            if (segment is "." or ".." || !segment.All(Allowed))
            {
                return null;
            }

            segments.Add(segment);
        }

        return segments;
    }

    private static bool Allowed(char character) => character is
        (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_' or '.' or '+';
}
