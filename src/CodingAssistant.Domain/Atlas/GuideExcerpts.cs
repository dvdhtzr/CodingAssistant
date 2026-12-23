using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CodingAssistant.Domain.Atlas;

/// <summary>
/// Chooses the bounded pieces of source that the model reads for each part of the guide. The choice is made from
/// names, facts and simple text patterns, so the same commit always gives the same pieces.
/// </summary>
public static partial class GuideExcerpts
{
    /// <summary>The most excerpt text for one model call, line numbers included.</summary>
    public const int MaxCharacters = 26_000;

    /// <summary>The most characters shown of one line. Longer lines are usually generated.</summary>
    public const int MaxLineCharacters = 240;

    /// <summary>The most text in one excerpt, so that each one fits in a single model message.</summary>
    public const int MaxPieceCharacters = 12_000;

    private const int HeadLines = 90;
    private const int WindowBefore = 4;
    private const int WindowAfter = 14;
    private const int WindowsPerFile = 3;

    public static IReadOnlyList<GuideExcerpt> Select(GuideSectionKind kind, IReadOnlyList<GuideFile> files, ProjectFacts facts)
    {
        var byPath = files.Where(f => f.Lines.Count > 0 && !Generated().IsMatch(f.Path))
            .ToDictionary(f => f.Path, StringComparer.Ordinal);
        var documents = Files(byPath, facts.Documents.Items.OrderBy(d => IsReadme(d.Path) ? 0 : 1));
        var projects = Files(byPath, facts.Projects.Items);
        var entries = facts.EntryPoints.Items.Where(e => byPath.ContainsKey(e.Path)).ToArray();
        var code = byPath.Values.Where(f => ProjectFactCollector.IsCode(f.Path) && !ProjectFactCollector.IsTest(f.Path)).ToArray();

        var pieces = kind switch
        {
            GuideSectionKind.Purpose =>
                [.. documents.Take(3).Select(Head), .. entries.Take(4).Select(e => Around(byPath[e.Path], e.Line, HeadLines)),
                    .. projects.Take(2).Select(Head), .. OnePerFolder(code).Take(4).Select(Head)],
            GuideSectionKind.Structure =>
                [.. entries.Take(4).Select(e => Around(byPath[e.Path], e.Line, HeadLines)), .. projects.Take(6).Select(Head),
                    .. OnePerFolder(code).Select(Head)],
            GuideSectionKind.Changes => [.. OnePerFolder(code).Select(Head), .. code.OrderByDescending(f => f.Lines.Count).Select(Head)],
            GuideSectionKind.Risks =>
                [.. code.SelectMany(f => Windows(f, RiskWords())), .. code.OrderByDescending(f => f.Lines.Count).Take(4).Select(Head)],
            GuideSectionKind.Questions =>
                [.. code.SelectMany(f => Windows(f, QuestionWords())), .. documents.Take(2).Select(Head),
                    .. entries.Take(3).Select(e => Around(byPath[e.Path], e.Line, HeadLines)), .. OnePerFolder(code).Select(Head)],
            _ => (IEnumerable<GuideExcerpt>)[],
        };
        return Fit(pieces);
    }

    private static bool IsReadme(string path) =>
        path[(path.LastIndexOf('/') + 1)..].StartsWith("readme", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<GuideFile> Files(Dictionary<string, GuideFile> byPath, IEnumerable<LocatedFact> facts) =>
        facts.Where(f => byPath.ContainsKey(f.Path)).Select(f => byPath[f.Path]).Distinct();

    /// <summary>The longest file of each folder first, so every area is seen before any area is seen twice.</summary>
    private static IEnumerable<GuideFile> OnePerFolder(IEnumerable<GuideFile> code) =>
        code.GroupBy(f => f.Path[..Math.Max(0, f.Path.LastIndexOf('/'))], StringComparer.Ordinal)
            .SelectMany(g => g.OrderByDescending(f => f.Lines.Count).ThenBy(f => f.Path, StringComparer.Ordinal)
                .Select((file, rank) => (File: file, Rank: rank)))
            .OrderBy(x => x.Rank).ThenBy(x => x.File.Path, StringComparer.Ordinal).Select(x => x.File);

    private static GuideExcerpt Head(GuideFile file) => Piece(file, 1, HeadLines);

    private static GuideExcerpt Around(GuideFile file, int line, int length) =>
        line <= length ? Piece(file, 1, length) : Piece(file, line - WindowBefore, line - WindowBefore + length - 1);

    private static IEnumerable<GuideExcerpt> Windows(GuideFile file, Regex pattern)
    {
        var next = 0;
        var found = 0;
        for (var i = 0; i < file.Lines.Count && found < WindowsPerFile; i++)
        {
            if (i >= next && pattern.IsMatch(file.Lines[i].AsSpan(0, Math.Min(file.Lines[i].Length, MaxLineCharacters))))
            {
                next = i + 1 + WindowAfter;
                found++;
                yield return Piece(file, i + 1 - WindowBefore, i + 1 + WindowAfter);
            }
        }
    }

    private static GuideExcerpt Piece(GuideFile file, int start, int end)
    {
        start = Math.Max(1, start);
        end = Math.Min(file.Lines.Count, end);
        var text = new StringBuilder();
        var last = start - 1;
        while (last < end && text.Length < MaxPieceCharacters - MaxLineCharacters - 40)
        {
            last++;
            text.Append(last.ToString(CultureInfo.InvariantCulture)).Append("| ").Append(Clean(file.Lines[last - 1])).Append('\n');
        }

        return new GuideExcerpt(file.Path, start, last, text.ToString());
    }

    private static string Clean(string line)
    {
        var shown = line.Length <= MaxLineCharacters ? line : line[..MaxLineCharacters] + " [line cut]";
        return string.Concat(shown.Select(c => char.IsControl(c) && c != '\t' || char.IsSurrogate(c) ? ' ' : c));
    }

    /// <summary>Takes pieces in order while they fit, and never shows the same lines twice.</summary>
    private static List<GuideExcerpt> Fit(IEnumerable<GuideExcerpt> pieces)
    {
        var chosen = new List<GuideExcerpt>();
        var used = 0;
        foreach (var piece in pieces)
        {
            if (chosen.Any(c => c.Path == piece.Path && c.StartLine <= piece.EndLine && piece.StartLine <= c.EndLine))
            {
                continue;
            }

            var size = piece.Text.Length + piece.Path.Length + 80;
            if (used + size > MaxCharacters)
            {
                if (chosen.Count > 0 && MaxCharacters - used < 1_500)
                {
                    break;
                }

                continue;
            }

            used += size;
            chosen.Add(piece);
        }

        return chosen;
    }

    [GeneratedRegex(@"(^|/)(package-lock\.json|[^/]*\.(min\.(js|css)|designer\.cs|g\.cs|d\.ts))$|(^|/)(vendor|third_party|Migrations)/",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Generated();

    [GeneratedRegex(@"\b(TODO|FIXME|HACK|XXX|password|secret|api_?key|eval\(|exec\(|innerHTML|dangerouslySetInnerHTML|subprocess|Process\.Start|FromSqlRaw|ExecuteSqlRaw|pickle\.loads|verify\s*=\s*False)|catch\s*(\(\s*Exception[^)]*\))?\s*\{?\s*\}|except\s*:",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex RiskWords();

    [GeneratedRegex(@"\b(TODO|FIXME|HACK|XXX|deprecated|obsolete|temporary|workaround|not implemented|NotImplemented)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex QuestionWords();
}
