using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;

namespace CodingAssistant.Application.Execution;

/// <summary>
/// The names a visitor could see in the saved pages: titles, labels, buttons, links and list options. QA needs them to
/// name a field the way the page does. It is not shown the code, so it cannot copy an answer from it.
/// </summary>
public static partial class WebPageNames
{
    private const int MaxLength = 6000;

    public static string Of(IEnumerable<EngineeringSourceFile> files)
    {
        var text = new StringBuilder();
        foreach (var page in files.Where(f => f.Path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            text.Append("PAGE ").Append(page.Path).Append('\n');
            var html = Hidden().Replace(page.Content, " ");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match match in Named().Matches(html))
            {
                Add(match.Groups["tag"].Value.ToLowerInvariant(), Tags().Replace(match.Groups["text"].Value, " "));
            }

            foreach (Match match in Attribute().Matches(html))
            {
                Add(match.Groups["name"].Value.ToLowerInvariant(), match.Groups["value"].Value);
            }

            void Add(string kind, string value)
            {
                var name = WebTestListRules.Line(WebUtility.HtmlDecode(value), 120);
                if (name.Length > 0 && seen.Add(kind + name) && text.Length < MaxLength)
                {
                    text.Append("- ").Append(kind).Append(": ").Append(name).Append('\n');
                }
            }
        }

        return text.ToString();
    }

    [GeneratedRegex(@"<!--.*?-->|<script\b.*?</script\s*>|<style\b.*?</style\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"<(?<tag>h[1-3]|label|legend|button|a|option|th|dt)\b[^>]*>(?<text>[^<]*(?:<(?!/\k<tag>)[^<]*)*)</\k<tag>", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Named();

    [GeneratedRegex(@"\b(?<name>aria-label|placeholder)\s*=\s*[""'](?<value>[^""'<>]{1,200})[""']", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Attribute();

    [GeneratedRegex("<[^>]*>", RegexOptions.None, 1000)]
    private static partial Regex Tags();
}
