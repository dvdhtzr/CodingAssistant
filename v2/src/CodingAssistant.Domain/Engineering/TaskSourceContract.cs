using System.Text.RegularExpressions;
using CodingAssistant.Domain.Planning;

namespace CodingAssistant.Domain.Engineering;

/// <summary>
/// Versioned, explicit, owner-approved source constraints. The plan hash binds the declarations.
/// This is a conservative literal-markup check, never a browser, behavioral or execution verdict.
/// </summary>
public static class TaskSourceContract
{
    public const string Prefix = "Task source contract: ";
    public const string RejectionCategory = "TASK_SOURCE_CONTRACT";
    private const string Version = "v1";
    private const int MaxRules = 16;
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);
    private static readonly Regex Name = new("^[a-z][a-z0-9-]{0,31}$", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex Token = new(
        @"<!--[\s\S]*?-->|<!doctype\s+html\s*>|<(?<raw>script|style|title|textarea|xmp|iframe|noembed|noframes|noscript)\b(?:[^<>""']|""[^""]*""|'[^']*')*>[\s\S]*?</\k<raw>\s*>|</(?<close>[a-z][a-z0-9-]*)\s*>|<(?<open>[a-z][a-z0-9-]*)(?<attrs>(?:[^<>""']|""[^""]*""|'[^']*')*)>|[^<]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex Attribute = new(
        @"\G\s+(?<key>[a-z_:][a-z0-9_:\-]*)(?:\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'|(?<bare>[^<>\s""'=\x60]+)))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
    private static readonly HashSet<string> Void = new(StringComparer.Ordinal)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
    };
    private static readonly HashSet<string> Inactive = new(StringComparer.Ordinal)
    {
        "template", "svg", "math",
    };
    private static readonly HashSet<string> Raw = new(StringComparer.Ordinal)
    {
        "script", "style", "title", "textarea", "xmp", "iframe", "noembed", "noframes", "noscript", "plaintext",
    };

    private sealed record Rule(int Ordinal, string Task, int Criterion, string Path, string Tag, string Selector, string Value)
    {
        public string Hint => Selector == "literal-name"
            ? $"{Task} criterion {Criterion}: {Path} requires exactly one enabled literal <{Tag}> named '{Value}' by aria-label or direct text."
            : $"{Task} criterion {Criterion}: {Path} requires exactly one literal <{Tag}> with {Selector} equal to '{Value}'.";
    }

    private sealed class Element(string tag, Dictionary<string, string> attributes, bool inactive)
    {
        public string Tag { get; } = tag;
        public Dictionary<string, string> Attributes { get; } = attributes;
        public bool Inactive { get; } = inactive;
        public bool Nested { get; set; }
        public System.Text.StringBuilder Text { get; } = new();
    }

    /// <summary>Reject malformed, duplicate or unsupported declarations before plan approval.</summary>
    public static void ValidatePlan(ImplementationOutline outline) => _ = Parse(outline);

    public static string Describe(ImplementationOutline outline, string taskId, bool staticWeb)
    {
        var rules = Active(outline, taskId, staticWeb);
        return rules.Count == 0 ? "" : (rules.Any(rule => rule.Selector == "literal-name")
            ? " APPROVED TASK SOURCE CONTRACT v2 (literal source only; preserve earlier tasks): "
            : " APPROVED TASK SOURCE CONTRACT v1 (literal source only; preserve earlier tasks): ")
            + string.Join(" ", rules.Select(rule => rule.Hint));
    }

    /// <summary>Validate the exact projected file set, including all earlier task constraints.</summary>
    public static string? Rejection(ImplementationOutline outline, string taskId, bool staticWeb,
        IReadOnlyList<EngineeringSourceFile> existing, EngineeringChangeSet changes)
    {
        var rules = Active(outline, taskId, staticWeb);
        if (rules.Count == 0)
        {
            return null;
        }

        var projected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in existing)
        {
            if (!projected.TryAdd(file.Path, file.Content))
            {
                return RejectionCategory + ": Existing source paths are ambiguous.";
            }
        }

        foreach (var file in changes.Files)
        {
            projected[file.Path] = file.Content;
        }

        var exact = projected.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var parsed = new Dictionary<string, IReadOnlyList<Element>>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            if (!parsed.TryGetValue(rule.Path, out var rows))
            {
                if (!exact.TryGetValue(rule.Path, out var html) || !TryElements(html, out rows))
                {
                    return RejectionCategory + ": Supply complete, unambiguous literal HTML. " + rule.Hint;
                }

                parsed.Add(rule.Path, rows);
            }

            if (rows.Count(row => !row.Inactive && row.Tag == rule.Tag &&
                (rule.Selector switch
                {
                    "text" => !row.Nested && row.Text.ToString().Trim() == rule.Value,
                    "literal-name" => LiteralName(row) == rule.Value,
                    _ => row.Attributes.TryGetValue(rule.Selector, out var value) && value == rule.Value,
                })) != 1)
            {
                return RejectionCategory + ": " + rule.Hint + " Preserve all earlier approved constraints.";
            }
        }

        return null;
    }

    private static string? LiteralName(Element element)
    {
        if (element.Attributes.ContainsKey("disabled") || element.Attributes.ContainsKey("aria-labelledby"))
        {
            return null;
        }

        var name = element.Attributes.TryGetValue("aria-label", out var label) ? label
            : element.Nested ? null : element.Text.ToString().Trim();
        return name is not null && !name.Contains('&') ? name : null;
    }

    private static IReadOnlyList<Rule> Active(ImplementationOutline outline, string taskId, bool staticWeb)
    {
        var rules = Parse(outline);
        if (rules.Count == 0)
        {
            return rules;
        }

        var ordinal = outline.Tasks.ToList().FindIndex(task => task.Id == taskId);
        if (!staticWeb || ordinal < 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return rules.Where(rule => rule.Ordinal <= ordinal).ToArray();
    }

    // Declarations occupy bounded existing TestStrategy entries (one declaration per line),
    // not a new mutable or model-controlled channel.
    // v1|task-id|criterion-ordinal|relative-html-path|native-tag|id/aria-label/text|literal
    // v2|task-id|criterion-ordinal|relative-html-path|button|literal-name|literal (quality opt-in only)
    private static IReadOnlyList<Rule> Parse(ImplementationOutline outline)
    {
        var result = new List<Rule>();
        foreach (var entry in outline.TestStrategy.SelectMany(entry => entry.Split('\n'))
            .Where(entry => entry.TrimStart().StartsWith("Task source contract:", StringComparison.OrdinalIgnoreCase)))
        {
            if (!entry.StartsWith(Prefix, StringComparison.Ordinal))
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            var parts = entry[Prefix.Length..].Split('|');
            if (result.Count >= MaxRules || parts.Length != 7 ||
                (parts[0] == Version ? parts[5] is not ("id" or "aria-label" or "text")
                    : parts[0] != "v2" || parts[4] != "button" || parts[5] != "literal-name" ||
                        !outline.TestStrategy.Contains(EngineeringSourceQuality.PlanMarker, StringComparer.Ordinal)) ||
                !int.TryParse(parts[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var criterion) ||
                parts[2] != criterion.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
                !SourceRules.IsSafePath(parts[3]) || !parts[3].EndsWith(".html", StringComparison.Ordinal) ||
                !Name.IsMatch(parts[4]) || Raw.Contains(parts[4]) || Inactive.Contains(parts[4]) ||
                parts[6].Length is < 1 or > 80 ||
                parts[6].Any(c => c < ' ' || c > '~' || c is '<' or '>' or '&' or '\'' or '"' or '\x60') ||
                parts[6] != parts[6].Trim())
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            var ordinal = outline.Tasks.ToList().FindIndex(task => task.Id == parts[1]);
            if (ordinal < 0 || criterion < 1 || criterion > outline.Tasks[ordinal].AcceptanceCriteria.Count)
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            var rule = new Rule(ordinal, parts[1], criterion, parts[3], parts[4], parts[5], parts[6]);
            if (result.Contains(rule))
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            result.Add(rule);
        }

        return result.OrderBy(rule => rule.Ordinal).ThenBy(rule => rule.Criterion).ToArray();
    }

    // Deliberately limited to balanced, literal HTML. Unknown or ambiguous syntax fails closed;
    // comments, raw text, foreign content and inert/hidden subtrees cannot satisfy a declaration.
    private static bool TryElements(string html, out IReadOnlyList<Element> rows)
    {
        var elements = new List<Element>();
        rows = elements;
        var stack = new Stack<Element>();
        try
        {
            var at = 0;
            foreach (Match token in Token.Matches(html))
            {
                if (token.Index != at)
                {
                    return false;
                }

                at += token.Length;
                if (token.Value.StartsWith("<!--", StringComparison.Ordinal) ||
                    token.Value.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (token.Groups["raw"].Success)
                {
                    if (stack.TryPeek(out var parent))
                    {
                        parent.Nested = true;
                    }

                    continue;
                }

                if (token.Groups["close"].Success)
                {
                    if (!stack.TryPop(out var closed) ||
                        closed.Tag != token.Groups["close"].Value.ToLowerInvariant())
                    {
                        return false;
                    }

                    continue;
                }

                if (token.Groups["open"].Success)
                {
                    var tag = token.Groups["open"].Value.ToLowerInvariant();
                    if (Raw.Contains(tag) || !TryAttributes(token.Groups["attrs"].Value, Void.Contains(tag), out var attrs))
                    {
                        return false;
                    }

                    var hasParent = stack.TryPeek(out var parent);
                    if (hasParent)
                    {
                        parent!.Nested = true;
                    }

                    var inactive = (hasParent && parent!.Inactive) || Inactive.Contains(tag) ||
                        attrs.ContainsKey("hidden") || attrs.ContainsKey("inert") ||
                        (attrs.TryGetValue("aria-hidden", out var hidden) && hidden.Equals("true", StringComparison.OrdinalIgnoreCase));
                    var row = new Element(tag, attrs, inactive);
                    elements.Add(row);
                    if (!Void.Contains(tag))
                    {
                        stack.Push(row);
                    }

                    continue;
                }

                if (stack.TryPeek(out var current))
                {
                    current.Text.Append(token.Value);
                }
            }

            return at == html.Length && stack.Count == 0;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool TryAttributes(string source, bool isVoid, out Dictionary<string, string> attributes)
    {
        attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var trimmed = source.TrimEnd();
        if (isVoid && trimmed.EndsWith('/') && (trimmed.Length == 1 ||
            char.IsWhiteSpace(trimmed[^2]) || trimmed[^2] is '\'' or '"'))
        {
            source = trimmed[..^1];
        }

        var at = 0;
        foreach (Match attribute in Attribute.Matches(source))
        {
            if (attribute.Index != at)
            {
                return false;
            }

            at += attribute.Length;
            var value = attribute.Groups["dq"].Success ? attribute.Groups["dq"].Value
                : attribute.Groups["sq"].Success ? attribute.Groups["sq"].Value : attribute.Groups["bare"].Value;
            if (!attributes.TryAdd(attribute.Groups["key"].Value, value))
            {
                return false;
            }
        }

        return string.IsNullOrWhiteSpace(source[at..]);
    }
}
