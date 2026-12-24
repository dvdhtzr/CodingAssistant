using System.Text;
using System.Text.RegularExpressions;
using CodingAssistant.Domain.Atlas;

namespace CodingAssistant.Domain.Changes;

/// <summary>Chooses what the model reads for a requested change. The same request and commit always give the same text.</summary>
public static partial class ChangeExcerpts
{
    public const int MaxCharacters = 30_000;
    public const int MaxListCharacters = 24_000;

    private const int Around = 30;

    /// <summary>The files the model may choose from, those that use words of the request first.</summary>
    public static IReadOnlyList<GuideFile> Candidates(string request, IReadOnlyList<GuideFile> files)
    {
        var words = Words(request);
        var used = 0;
        return [.. files.Where(f => f.Lines.Count > 0 && !Generated().IsMatch(f.Path))
            .OrderByDescending(f => words.Sum(w => (f.Path.Contains(w, StringComparison.OrdinalIgnoreCase) ? 5 : 0) +
                (f.Content.Contains(w, StringComparison.OrdinalIgnoreCase) ? 1 : 0)))
            .ThenBy(f => f.Path, StringComparer.Ordinal)
            .TakeWhile(f => (used += f.Path.Length + 16) <= MaxListCharacters)];
    }

    /// <summary>A small file as a whole. Of a large one, the lines around words of the request.</summary>
    public static IReadOnlyList<GuideExcerpt> Of(string request, IReadOnlyList<GuideFile> chosen)
    {
        var words = Words(request);
        var room = MaxCharacters / Math.Max(1, chosen.Count);
        return [.. chosen.SelectMany(f => f.Content.Length + f.Lines.Count <= room ? Pieces(f, [(1, f.Lines.Count)], room) : Pieces(f, Ranges(f, words), room))];
    }

    private static string[] Words(string request) =>
        [.. Word().Matches(request).Select(m => m.Value.ToUpperInvariant()).Distinct(StringComparer.Ordinal).Take(40)];

    private static IEnumerable<(int Start, int End)> Ranges(GuideFile file, string[] words)
    {
        var hits = file.Lines.Select((text, i) => (Line: i + 1, Hits: words.Count(w => text.Contains(w, StringComparison.OrdinalIgnoreCase))))
            .Where(l => l.Hits > 0).OrderByDescending(l => l.Hits).ThenBy(l => l.Line).Select(l => l.Line);
        var shown = new List<(int Start, int End)>();
        foreach (var line in hits.Append(1))
        {
            if (!shown.Any(s => line >= s.Start && line <= s.End))
            {
                // Never the same line twice, because an edit must find its text once.
                var start = Math.Max(1, Math.Max(line - Around, shown.Where(s => s.End < line).Select(s => s.End + 1).DefaultIfEmpty(1).Max()));
                var end = Math.Min(file.Lines.Count, Math.Min(line + Around, shown.Where(s => s.Start > line).Select(s => s.Start - 1).DefaultIfEmpty(int.MaxValue).Min()));
                shown.Add((start, end));
                yield return (start, end);
            }
        }
    }

    private static IEnumerable<GuideExcerpt> Pieces(GuideFile file, IEnumerable<(int Start, int End)> ranges, int room)
    {
        foreach (var (start, last) in ranges)
        {
            var text = new StringBuilder();
            var (first, end) = (start, last);
            for (var line = start; line <= end; line++)
            {
                var next = Shown(file.Lines[line - 1]);
                if (next.Length + 1 > room)
                {
                    end = line - 1;
                    break;
                }

                room -= next.Length + 1;
                text.Append(next).Append('\n');
                if (text.Length > GuideExcerpts.MaxPieceCharacters - 2_000)
                {
                    yield return new GuideExcerpt(file.Path, first, line, text.ToString());
                    (first, text) = (line + 1, new StringBuilder());
                }
            }

            if (text.Length > 0)
            {
                yield return new GuideExcerpt(file.Path, first, end, text.ToString());
            }
        }
    }

    /// <summary>The line as it is, because the model has to copy it. Only what the transport cannot carry is replaced.</summary>
    private static string Shown(string line) => string.Concat(line.Select(c => char.IsControl(c) && c != '\t' || char.IsSurrogate(c) ? ' ' : c));

    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9_]{3,40}", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    [GeneratedRegex(@"(^|/)(package-lock\.json|[^/]*\.(min\.(js|css)|designer\.cs|g\.cs))$|(^|/)(\.git[^/]*|vendor|third_party)(/|$)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Generated();
}
