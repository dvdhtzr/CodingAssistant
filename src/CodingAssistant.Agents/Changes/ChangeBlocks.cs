using CodingAssistant.Application.Changes;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Changes;

namespace CodingAssistant.Agents.Changes;

/// <summary>
/// Reads search and replace blocks. Code stands in them as it is, because small models forget to escape quotation marks
/// when they have to put code into JSON.
/// </summary>
internal static class ChangeBlocks
{
    private enum Part
    {
        Outside,
        Search,
        Replace,
    }

    /// <summary>The proposal, or null when the text is not in the required form. Nothing incomplete is accepted.</summary>
    public static ProposedChange? Read(string text, IReadOnlyDictionary<string, GuideFile> files)
    {
        var edits = new List<ChangeEdit>();
        List<string> summary = [], search = [], replace = [];
        string? path = null;
        var part = Part.Outside;
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            switch (part, line.TrimEnd())
            {
                case (Part.Outside, "<<<<<<< SEARCH") when path is not null:
                    (part, search, replace) = (Part.Search, [], []);
                    break;
                case (Part.Search, "======="):
                    part = Part.Replace;
                    break;
                case (Part.Replace, ">>>>>>> REPLACE"):
                    edits.Add(Edit(path!, search, replace, files));
                    part = Part.Outside;
                    break;
                case (_, "<<<<<<< SEARCH" or ">>>>>>> REPLACE"):
                    return null;
                case (Part.Search, _):
                    search.Add(line);
                    break;
                case (Part.Replace, _):
                    replace.Add(line);
                    break;
                case (_, var said) when said.StartsWith("FILE:", StringComparison.Ordinal):
                    path = said[5..].Trim().Trim('`');
                    break;
                case (_, var said) when path is null && !said.StartsWith("```", StringComparison.Ordinal):
                    summary.Add(said.StartsWith("SUMMARY:", StringComparison.Ordinal) ? said[8..] : said);
                    break;
            }
        }

        var words = string.Concat(string.Join(' ', summary).Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        return part == Part.Outside && edits.Count > 0 ? new ProposedChange(words, edits) : null;
    }

    private static ChangeEdit Edit(string path, List<string> search, List<string> replace, IReadOnlyDictionary<string, GuideFile> files)
    {
        string oldText = Lines(search), newText = Lines(replace);

        // The last line of a file may have no line end.
        return oldText.Length > 0 && files.GetValueOrDefault(path)?.Content.ReplaceLineEndings("\n") is { } content &&
            !content.Contains(oldText, StringComparison.Ordinal) && content.EndsWith(oldText[..^1], StringComparison.Ordinal)
            ? new ChangeEdit(path, oldText[..^1], newText.TrimEnd('\n'))
            : new ChangeEdit(path, oldText, newText);
    }

    private static string Lines(List<string> lines) => string.Concat(lines.Select(l => l + "\n"));
}
