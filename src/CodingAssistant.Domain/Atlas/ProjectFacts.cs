namespace CodingAssistant.Domain.Atlas;

/// <summary>One saved file of an imported commit, as the fact collector and the guide read it.</summary>
public sealed record GuideFile(string Path, string Content)
{
    private string[]? _lines;

    /// <summary>The lines of the file without their line ends. A final line end does not start another line.</summary>
    public IReadOnlyList<string> Lines => _lines ??= Split(Content);

    public string Name => Path[(Path.LastIndexOf('/') + 1)..];

    private static string[] Split(string content)
    {
        if (content.Length == 0)
        {
            return [];
        }

        var lines = content.Split('\n');
        var count = lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        return [.. lines.Take(count).Select(line => line.TrimEnd('\r'))];
    }
}

/// <summary>How much of the commit is written in one language.</summary>
public sealed record LanguageFact(string Name, int Files, int Lines);

/// <summary>One fact with the place that shows it.</summary>
public sealed record LocatedFact(string Name, string Detail, string Path, int Line);

/// <summary>A list of facts, cut at a fixed length. <see cref="Total"/> is the number found.</summary>
public sealed record FactList(int Total, IReadOnlyList<LocatedFact> Items);

/// <summary>
/// What can be read from an imported commit without a model. Every located fact names a saved file and line. The facts
/// come from file names and text only: nothing is built, evaluated, restored or run, so they can miss things that
/// only a build would show.
/// </summary>
public sealed record ProjectFacts(int Files, int Lines, IReadOnlyList<LanguageFact> Languages, FactList Projects,
    FactList EntryPoints, FactList Dependencies, FactList Tests, FactList Automation, FactList Documents);
