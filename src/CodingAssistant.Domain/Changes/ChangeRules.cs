using System.Globalization;
using System.Text.RegularExpressions;
using CodingAssistant.Domain.Atlas;

namespace CodingAssistant.Domain.Changes;

/// <summary>One exact replacement. An empty <c>OldText</c> with a path that does not exist yet adds a file.</summary>
public sealed record ChangeEdit(string Path, string OldText, string NewText);

/// <summary><c>Before</c> is null for a new file.</summary>
public sealed record ChangedFile(string Path, string? Before, string After);

/// <summary>Either the changed files, or the one problem that has to be fixed first.</summary>
public sealed record ChangeCheck(IReadOnlyList<ChangedFile> Files, string? Problem);

/// <summary>
/// Applies proposed edits to the saved text of a commit, in memory only. An edit counts only if its old text is found
/// exactly once, so the owner sees precisely what would change and nothing is guessed.
/// </summary>
public static partial class ChangeRules
{
    public const int MaxEdits = 12;
    public const int MaxFiles = 5;
    public const int MaxEditCharacters = 12_000;
    public const int MinRequest = 10;
    public const int MaxRequest = 2_000;
    public const int MinSummary = 10;
    public const int MaxSummary = 600;

    public static ChangeCheck Apply(IReadOnlyList<ChangeEdit> edits, IReadOnlyDictionary<string, GuideFile> files)
    {
        if (edits.Count is 0 or > MaxEdits)
        {
            return Refused(string.Create(CultureInfo.InvariantCulture, $"Give 1 to {MaxEdits} edits."));
        }

        var changed = new Dictionary<string, ChangedFile>(StringComparer.Ordinal);
        for (var i = 0; i < edits.Count; i++)
        {
            if (Problem(edits[i], files, changed) is { } problem)
            {
                return Refused(string.Create(CultureInfo.InvariantCulture, $"Edit {i + 1}: {problem}"));
            }
        }

        return changed.Count > MaxFiles
            ? Refused(string.Create(CultureInfo.InvariantCulture, $"Change at most {MaxFiles} files."))
            : changed.Values.All(f => f.Before == f.After) ? Refused("The edits change nothing.")
            : new ChangeCheck([.. changed.Values.Where(f => f.Before != f.After).OrderBy(f => f.Path, StringComparer.Ordinal)], null);
    }

    private static ChangeCheck Refused(string problem) => new([], problem);

    private static string? Problem(ChangeEdit edit, IReadOnlyDictionary<string, GuideFile> files, Dictionary<string, ChangedFile> changed)
    {
        if (!SafePath().IsMatch(edit.Path) || edit.Path.Split('/').Any(p => p is "" or "." or "..") || Refuses().IsMatch(edit.Path))
        {
            return "This path may not be changed.";
        }

        if (edit.OldText.Length > MaxEditCharacters || edit.NewText.Length > MaxEditCharacters)
        {
            return "The edit is too long. Replace fewer lines.";
        }

        if (edit.NewText.Any(IsHidden))
        {
            return "The new text has characters that cannot be seen.";
        }

        var oldText = edit.OldText.ReplaceLineEndings("\n");
        var newText = edit.NewText.ReplaceLineEndings("\n");
        var current = changed.TryGetValue(edit.Path, out var before) ? before.After : files.GetValueOrDefault(edit.Path)?.Content;
        if (current is null)
        {
            // Another spelling of a known path would be a second file here, but the same file on Windows.
            if (oldText.Length > 0 || newText.Length == 0 || files.Keys.Any(p => p.Equals(edit.Path, StringComparison.OrdinalIgnoreCase)))
            {
                return "The project has no file with exactly this path.";
            }

            changed[edit.Path] = new ChangedFile(edit.Path, null, newText.EndsWith('\n') ? newText : newText + "\n");
            return null;
        }

        var windows = current.Contains("\r\n", StringComparison.Ordinal);
        if (windows)
        {
            (oldText, newText) = (oldText.Replace("\n", "\r\n", StringComparison.Ordinal), newText.Replace("\n", "\r\n", StringComparison.Ordinal));
        }

        var at = oldText.Length == 0 ? -1 : current.IndexOf(oldText, StringComparison.Ordinal);
        if (at < 0)
        {
            return "The old text is not in the file. Copy it exactly, with its spaces.";
        }

        if (current.IndexOf(oldText, at + 1, StringComparison.Ordinal) >= 0)
        {
            return "The old text is in the file more than once. Copy more lines around it.";
        }

        changed[edit.Path] = new ChangedFile(edit.Path, before is null ? current : before.Before, current[..at] + newText + current[(at + oldText.Length)..]);
        return null;
    }

    /// <summary>Text that a reader would not see, or that would show the code in another order.</summary>
    private static bool IsHidden(char c) => (char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ||
        c is '\u061C' or '\uFEFF' or (>= '\u200B' and <= '\u200F') or (>= '\u2028' and <= '\u202E') or (>= '\u2060' and <= '\u2069');

    [GeneratedRegex(@"^[A-Za-z0-9._@+\-/]{1,300}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafePath();

    /// <summary>What runs on GitHub or in Git, and files that tools write.</summary>
    [GeneratedRegex(@"(^|/)\.git[^/]*(/|\z)|(^|/)\.husky/|(^|/)(package-lock\.json|yarn\.lock|pnpm-lock\.yaml|packages\.lock\.json|nuget\.config|\.npmrc)\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Refuses();
}
