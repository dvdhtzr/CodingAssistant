using System.Text.RegularExpressions;
using CodingAssistant.Domain.Planning;

namespace CodingAssistant.Domain.Engineering;

/// <summary>
/// Optional, owner-approved source-only contract for a complete linked offline app at every task save.
/// A deliberately narrow lexical check, not a general HTML parser, syntax test, sandbox or runtime authority.
/// </summary>
public static class StaticWebTaskAssetContract
{
    public const string PlanMarker = "Source contract: static-web-linked-app-v1";
    public const string RejectionCategory = "STATIC_WEB_ASSET_LINKS";
    public const string Correction = RejectionCategory +
        ": Preserve root index.html and app.js. Return every new linked asset as a complete file in the same response; " +
        "reference the exact saved path and case. Link every JavaScript and CSS file locally. No inline scripts or external assets.";

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);
    private static readonly Regex Comments = new(@"<!--.*?-->", RegexOptions.Singleline | RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex Tags = new(@"<(?<tag>script|link)\b(?<attrs>[^<>]*)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex Attributes = new(
        @"(?<key>[a-z_:][a-z0-9_:\-]*)\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)')",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex ScriptBody = new(@"<script\b[^<>]*>(?<body>.*?)</script\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, Timeout);

    public static bool Enabled(ImplementationOutline outline) =>
        outline.TestStrategy.Contains(PlanMarker, StringComparer.Ordinal);

    // Project precisely the same case-insensitive replacements that CompleteTask applies:
    // a replacement does not rename an existing file, even when its proposed casing differs.
    public static bool Accepts(IReadOnlyList<EngineeringSourceFile> existing, EngineeringChangeSet changes)
    {
        var projected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in existing)
        {
            if (!projected.TryAdd(file.Path, file.Content))
            {
                return false;
            }
        }

        foreach (var file in changes.Files)
        {
            projected[file.Path] = file.Content;
        }

        if (projected.Count > EngineeringLimits.MaxDistinctFiles ||
            projected.Values.Sum(content => (long)content.Length) > EngineeringLimits.MaxTotalCharacters ||
            projected.Keys.Any(path => !SourceRules.IsSafePath(path) ||
                Path.GetExtension(path) is not (".html" or ".js" or ".css" or ".json")))
        {
            return false;
        }

        var exact = projected.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        if (!exact.TryGetValue("index.html", out var html) || !exact.ContainsKey("app.js") ||
            exact.Keys.Count(path => path.EndsWith(".html", StringComparison.Ordinal)) != 1)
        {
            return false;
        }

        try
        {
            html = Comments.Replace(html, "");
            var linked = new HashSet<string>(StringComparer.Ordinal);
            var scripts = 0;
            foreach (Match tag in Tags.Matches(html))
            {
                var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match attribute in Attributes.Matches(tag.Groups["attrs"].Value))
                {
                    var value = attribute.Groups["dq"].Success ? attribute.Groups["dq"].Value : attribute.Groups["sq"].Value;
                    if (!attributes.TryAdd(attribute.Groups["key"].Value, value))
                    {
                        return false;
                    }
                }

                var script = tag.Groups["tag"].Value.Equals("script", StringComparison.OrdinalIgnoreCase);
                if (!script && (!attributes.TryGetValue("rel", out var relation) || relation != "stylesheet"))
                {
                    return false;
                }

                if (!attributes.TryGetValue(script ? "src" : "href", out var reference))
                {
                    return false;
                }

                var path = reference.StartsWith("./", StringComparison.Ordinal) ? reference[2..]
                    : reference.StartsWith('/') ? reference[1..] : reference;
                if (!SourceRules.IsSafePath(path) || !path.EndsWith(script ? ".js" : ".css", StringComparison.Ordinal) ||
                    !exact.ContainsKey(path) || !linked.Add(path))
                {
                    return false;
                }

                if (script)
                {
                    scripts++;
                }
            }

            var bodies = ScriptBody.Matches(html);
            return scripts > 0 && bodies.Count == scripts && bodies.All(body => string.IsNullOrWhiteSpace(body.Groups["body"].Value)) &&
                exact.Keys.Where(path => path.EndsWith(".js", StringComparison.Ordinal) || path.EndsWith(".css", StringComparison.Ordinal))
                    .All(linked.Contains);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
