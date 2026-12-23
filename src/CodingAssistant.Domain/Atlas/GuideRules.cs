namespace CodingAssistant.Domain.Atlas;

/// <summary>
/// The fixed parts of a project guide, in reading order. Each part is one model answer. The numbers are saved, so 3 is
/// never used again: it was a "Risks" part, removed because a trial showed its warnings were not reliable.
/// </summary>
public enum GuideSectionKind
{
    Purpose = 0,
    Structure = 1,
    Changes = 2,
    Questions = 4,
}

/// <summary>One sentence of the guide and the lines it is about. The place is checked; the sentence is the model's.</summary>
public sealed record GuideStatement(string Text, string Path, int StartLine, int EndLine);

/// <summary>
/// One saved part of a guide. <see cref="LeftOut"/> counts statements dropped because their place did not check out.
/// <see cref="Answered"/> is false when the model gave no usable answer at all.
/// </summary>
public sealed record GuideSection(GuideSectionKind Kind, IReadOnlyList<GuideStatement> Statements, int LeftOut, bool Answered);

/// <summary>A run of lines of one file that the model is shown.</summary>
public sealed record GuideExcerpt(string Path, int StartLine, int EndLine, string Text);

/// <summary>What a guide statement must look like, and the check of its place.</summary>
public static class GuideRules
{
    public const int MaxStatements = 8;

    public const int MinTextLength = 12;

    public const int MaxTextLength = 400;

    /// <summary>A statement about more lines than this does not point anywhere useful.</summary>
    public const int MaxLines = 200;

    public static string Heading(GuideSectionKind kind) => kind switch
    {
        GuideSectionKind.Purpose => "What it does",
        GuideSectionKind.Structure => "How it is built up",
        GuideSectionKind.Changes => "Where to change what",
        GuideSectionKind.Questions => "Open questions",
        _ => throw new DomainException(ErrorCode.InvalidInput),
    };

    /// <summary>
    /// Keeps the statements whose file and lines exist in the commit and lie inside one excerpt that the model was shown.
    /// A place it was not shown can only be a guess, even when it happens to exist. Repeated sentences count as left out.
    /// </summary>
    public static GuideSection Check(GuideSectionKind kind, IReadOnlyList<GuideStatement> proposed,
        IReadOnlyDictionary<string, GuideFile> files, IReadOnlyList<GuideExcerpt> shown)
    {
        var kept = new List<GuideStatement>();
        var texts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var statement in proposed)
        {
            var text = string.Join(' ', statement.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (kept.Count < MaxStatements && text.Length is >= MinTextLength and <= MaxTextLength && !text.Any(Hidden) &&
                PlaceExists(statement, files) && shown.Any(e => e.Path == statement.Path &&
                    e.StartLine <= statement.StartLine && statement.EndLine <= e.EndLine) && texts.Add(text))
            {
                kept.Add(statement with { Text = text });
            }
        }

        return new GuideSection(kind, kept, proposed.Count - kept.Count, Answered: true);
    }

    /// <summary>Control characters, and invisible ones that can make text read differently from what is saved.</summary>
    private static bool Hidden(char c) =>
        char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format;

    private static bool PlaceExists(GuideStatement statement, IReadOnlyDictionary<string, GuideFile> files) =>
        files.TryGetValue(statement.Path, out var file) && statement.StartLine >= 1 &&
        statement.EndLine >= statement.StartLine && statement.EndLine <= file.Lines.Count &&
        statement.EndLine - statement.StartLine < MaxLines;
}
