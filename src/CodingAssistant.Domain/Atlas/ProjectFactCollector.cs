using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodingAssistant.Domain.Atlas;

/// <summary>
/// Reads <see cref="ProjectFacts"/> from the saved text of an imported commit. Imported text is data: patterns are
/// matched line by line in linear time, and no project file is evaluated.
/// </summary>
public static partial class ProjectFactCollector
{
    /// <summary>The most facts kept per list. The total is always counted.</summary>
    public const int MaxFacts = 200;

    private const int MaxNameLength = 160;

    private static readonly Dictionary<string, string> LanguageNames = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "C#",
        [".razor"] = "Razor",
        [".cshtml"] = "Razor",
        [".fs"] = "F#",
        [".ts"] = "TypeScript",
        [".tsx"] = "TypeScript",
        [".js"] = "JavaScript",
        [".jsx"] = "JavaScript",
        [".mjs"] = "JavaScript",
        [".cjs"] = "JavaScript",
        [".vue"] = "Vue",
        [".py"] = "Python",
        [".java"] = "Java",
        [".go"] = "Go",
        [".rs"] = "Rust",
        [".cpp"] = "C++",
        [".cc"] = "C++",
        [".hpp"] = "C++",
        [".h"] = "C or C++",
        [".html"] = "HTML",
        [".css"] = "CSS",
        [".sql"] = "SQL",
        [".md"] = "Markdown",
        [".markdown"] = "Markdown",
    };

    public static ProjectFacts Collect(IEnumerable<GuideFile> source)
    {
        var files = source.OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        var projects = new List<LocatedFact>();
        var entries = new List<LocatedFact>();
        var dependencies = new List<LocatedFact>();
        var tests = new List<LocatedFact>();
        foreach (var file in files)
        {
            Manifest(file, projects, entries, dependencies);
            if (IsTest(file.Path))
            {
                if (file.Lines.Count > 0 && IsCode(file.Path))
                {
                    tests.Add(new(file.Name, "Test file", file.Path, 1));
                }
            }
            else
            {
                EntryPoint(file, entries);
            }
        }

        var languages = files.Where(f => LanguageNames.ContainsKey(Extension(f.Path)))
            .GroupBy(f => LanguageNames[Extension(f.Path)])
            .Select(g => new LanguageFact(g.Key, g.Count(), g.Sum(f => f.Lines.Count)))
            .OrderByDescending(l => l.Lines).ThenBy(l => l.Name, StringComparer.Ordinal);
        return new ProjectFacts(files.Length, files.Sum(f => f.Lines.Count), [.. languages], Cut(projects), Cut(entries),
            Cut(dependencies), Cut(tests),
            Cut(files.Where(IsAutomation).Select(f => new LocatedFact(f.Name, "Automatic workflow", f.Path, 1))),
            Cut(files.Where(f => IsDocument(f.Path) && f.Lines.Count > 0)
                .OrderBy(f => f.Path.Count(c => c == '/')).ThenBy(f => f.Path, StringComparer.Ordinal)
                .Select(f => new LocatedFact(f.Name, "Document", f.Path, 1))));
    }

    /// <summary>True for a file in a test folder or with a usual test name. A guess from the name, not a test run.</summary>
    public static bool IsTest(string path) => TestPath().IsMatch(path);

    /// <summary>True for program source: a known language that is not documentation.</summary>
    public static bool IsCode(string path) =>
        LanguageNames.TryGetValue(Extension(path), out var language) && language != "Markdown";

    public static bool IsDocument(string path) => Extension(path).ToLowerInvariant() is ".md" or ".markdown";

    internal static bool IsTestPackage(string line) => TestSdk().IsMatch(line);

    private static bool IsAutomation(GuideFile file) =>
        file.Path.StartsWith(".github/workflows/", StringComparison.OrdinalIgnoreCase) && file.Lines.Count > 0;

    private static string Extension(string path) => Path.GetExtension(path);

    private static void Manifest(GuideFile file, List<LocatedFact> projects, List<LocatedFact> entries,
        List<LocatedFact> dependencies)
    {
        if (file.Lines.Count == 0)
        {
            return;
        }

        switch (file.Name.ToLowerInvariant())
        {
            case "package.json":
                PackageJson(file, projects, entries, dependencies);
                return;
            case "pom.xml":
                projects.Add(new(Folder(file), "Maven project", file.Path, 1));
                Section(file, dependencies, PomStart(), PomEnd(), PomArtifactPattern, "Maven package");
                return;
            case "pyproject.toml":
                projects.Add(new(Folder(file), "Python project", file.Path, 1));
                Section(file, dependencies, PyDependencyStart(), PyDependencyEnd(), PyDependencyPattern, "Python package");
                return;
            case "requirements.txt":
                Matches(file, dependencies, RequirementPattern, "Python package");
                return;
            case "go.mod":
                projects.Add(new(Folder(file), "Go module", file.Path, 1));
                Matches(file, dependencies, GoRequirementPattern, "Go module");
                return;
            case "cargo.toml":
                projects.Add(new(Folder(file), "Rust package", file.Path, 1));
                Section(file, dependencies, CargoStart(), CargoEnd(), CargoPattern, "Rust package");
                return;
        }

        switch (Extension(file.Path).ToLowerInvariant())
        {
            // A solution file only lists projects. Counting it as one made guides name one project too many.
            case ".csproj" or ".fsproj":
                projects.Add(new(Path.GetFileNameWithoutExtension(file.Name),
                    file.Lines.Any(IsTestPackage) ? ".NET test project" : ".NET project", file.Path, 1));
                Matches(file, dependencies, PackageReferencePattern, ".NET package");
                break;
        }
    }

    private static void Matches(GuideFile file, List<LocatedFact> into, Regex pattern, string detail)
    {
        for (var i = 0; i < file.Lines.Count; i++)
        {
            foreach (Match match in pattern.Matches(file.Lines[i]))
            {
                Add(into, file, i + 1, match, detail);
            }
        }
    }

    /// <summary>Matches only between a start line and the next end line, for formats that group their dependencies.</summary>
    private static void Section(GuideFile file, List<LocatedFact> into, Regex start, Regex end, Regex pattern, string detail)
    {
        var inside = false;
        for (var i = 0; i < file.Lines.Count; i++)
        {
            var line = file.Lines[i];
            if (!inside)
            {
                inside = start.IsMatch(line);
                continue;
            }

            if (end.IsMatch(line))
            {
                inside = start.IsMatch(line);
                continue;
            }

            if (pattern.Match(line) is { Success: true } match)
            {
                Add(into, file, i + 1, match, detail);
            }
        }
    }

    private static void Add(List<LocatedFact> into, GuideFile file, int line, Match match, string detail)
    {
        var version = match.Groups["version"].Value.Trim();
        into.Add(new(Short(match.Groups["name"].Value),
            version.Length is > 0 and <= 60 ? detail + ", " + version : detail, file.Path, line));
    }

    private static void PackageJson(GuideFile file, List<LocatedFact> projects, List<LocatedFact> entries,
        List<LocatedFact> dependencies)
    {
        JsonDocument json;
        try
        {
            json = JsonDocument.Parse(file.Content);
        }
        catch (JsonException)
        {
            projects.Add(new(Folder(file), "Node.js package; its package.json could not be read", file.Path, 1));
            return;
        }

        using (json)
        {
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            var name = root.TryGetProperty("name", out var given) && given.ValueKind == JsonValueKind.String
                ? given.GetString()!.Trim() : "";
            projects.Add(new(name.Length == 0 ? Folder(file) : Short(name), "Node.js package", file.Path, 1));
            if (root.TryGetProperty("main", out var main) && main.ValueKind == JsonValueKind.String)
            {
                entries.Add(new(Short(main.GetString()!), "Main file of the package", file.Path, LineOf(file, "main", 0)));
            }

            foreach (var (key, detail) in new[]
            {
                ("scripts", "Command"), ("dependencies", "Node.js package"), ("devDependencies", "Node.js package, for development"),
            })
            {
                if (!root.TryGetProperty(key, out var group) || group.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var from = LineOf(file, key, 0);
                foreach (var item in group.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String))
                {
                    var line = LineOf(file, item.Name, from - 1);
                    if (key != "scripts")
                    {
                        dependencies.Add(new(Short(item.Name), detail + ", " + Short(item.Value.GetString()!), file.Path, line));
                    }
                    else if (item.Name is "start" or "dev" or "serve")
                    {
                        entries.Add(new("npm run " + item.Name, detail, file.Path, line));
                    }
                }
            }
        }
    }

    /// <summary>The first line at or after <paramref name="from"/> (zero-based) that holds this JSON property name.</summary>
    private static int LineOf(GuideFile file, string property, int from)
    {
        var quoted = "\"" + property + "\"";
        for (var i = Math.Max(0, from); i < file.Lines.Count; i++)
        {
            if (file.Lines[i].Contains(quoted, StringComparison.Ordinal))
            {
                return i + 1;
            }
        }

        return 1;
    }

    private static void EntryPoint(GuideFile file, List<LocatedFact> entries)
    {
        var (pattern, detail) = Extension(file.Path).ToLowerInvariant() switch
        {
            ".cs" => (DotNetMain(), ".NET program start"),
            ".py" => (PythonMain(), "Python program start"),
            ".go" => (GoMain(), "Go program start"),
            ".rs" => (RustMain(), "Rust program start"),
            ".java" => (JavaMain(), "Java program start"),
            _ => (null, ""),
        };
        if (pattern is not null)
        {
            for (var i = 0; i < file.Lines.Count; i++)
            {
                if (pattern.IsMatch(file.Lines[i]))
                {
                    entries.Add(new(file.Name, detail, file.Path, i + 1));
                    return;
                }
            }
        }

        if (file.Lines.Count == 0)
        {
            return;
        }

        if (file.Name == "Program.cs")
        {
            entries.Add(new(file.Name, ".NET program start, from the file name", file.Path, 1));
        }
        else if (file.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase))
        {
            entries.Add(new(file.Name, "Web page", file.Path, 1));
        }
    }

    private static string Folder(GuideFile file)
    {
        var parts = file.Path.Split('/');
        return parts.Length > 1 ? parts[^2] : "(top folder)";
    }

    private static string Short(string value)
    {
        var clean = string.Concat(value.Where(c => !char.IsControl(c))).Trim();
        return clean.Length <= MaxNameLength ? clean : clean[..MaxNameLength];
    }

    private static FactList Cut(IEnumerable<LocatedFact> facts)
    {
        var all = facts.ToArray();
        return new FactList(all.Length, [.. all.Take(MaxFacts)]);
    }

    private const RegexOptions Linear = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    [GeneratedRegex(@"(^|/)(tests?|__tests__|specs?)/|(^|/)[^/]*\.Tests?/|(^|/)test_[^/]*\.py$|_test\.(go|py)$|\.(test|spec)\.[a-z]+$|Tests?\.(cs|java)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex TestPath();

    [GeneratedRegex(@"Microsoft\.NET\.Test\.Sdk|""xunit|""NUnit""|""MSTest", RegexOptions.CultureInvariant)]
    private static partial Regex TestSdk();

    // Reused instances: a non-backtracking pattern cannot be source generated, and it keeps hostile lines linear.
    internal static readonly Regex PackageReferencePattern =
        new(@"<PackageReference\s[^>]*?Include\s*=\s*""(?<name>[^""]+)""([^>]*?\sVersion\s*=\s*""(?<version>[^""]*)"")?", Linear);

    private static readonly Regex RequirementPattern =
        new(@"^\s*(?<name>[A-Za-z0-9][A-Za-z0-9._-]*)(\[[^\]]*\])?\s*(?<version>[<>=!~][^#;]*)?", Linear);

    private static readonly Regex PyDependencyPattern =
        new(@"^\s*[""'](?<name>[A-Za-z0-9][A-Za-z0-9._-]*)(\[[^\]]*\])?\s*(?<version>[<>=!~][^""';]*)?", Linear);

    private static readonly Regex GoRequirementPattern =
        new(@"^\s*(require\s+)?(?<name>[a-z0-9][A-Za-z0-9.-]*\.[a-z]+/[^\s]+)\s+(?<version>v[^\s]+)", Linear);

    private static readonly Regex CargoPattern =
        new(@"^\s*(?<name>[A-Za-z0-9_-]+)\s*=\s*(""(?<version>[^""]*)"")?", Linear);

    private static readonly Regex PomArtifactPattern = new(@"<artifactId>(?<name>[^<]+)</artifactId>", Linear);

    [GeneratedRegex(@"<dependency>", RegexOptions.CultureInvariant)]
    private static partial Regex PomStart();

    [GeneratedRegex(@"</dependency>", RegexOptions.CultureInvariant)]
    private static partial Regex PomEnd();

    [GeneratedRegex(@"^\s*dependencies\s*=\s*\[\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PyDependencyStart();

    [GeneratedRegex(@"^\s*\]", RegexOptions.CultureInvariant)]
    private static partial Regex PyDependencyEnd();

    [GeneratedRegex(@"^\s*\[(dev-|build-)?dependencies\]", RegexOptions.CultureInvariant)]
    private static partial Regex CargoStart();

    [GeneratedRegex(@"^\s*\[", RegexOptions.CultureInvariant)]
    private static partial Regex CargoEnd();

    [GeneratedRegex(@"\bstatic\s+(async\s+)?(void|int|Task|Task<int>)\s+Main\s*\(|\bWebApplication\.CreateBuilder\(|\bHost\.Create(Default|Application)Builder\(",
        RegexOptions.CultureInvariant)]
    private static partial Regex DotNetMain();

    [GeneratedRegex(@"^if\s+__name__\s*==\s*[""']__main__[""']", RegexOptions.CultureInvariant)]
    private static partial Regex PythonMain();

    [GeneratedRegex(@"^func\s+main\(\)", RegexOptions.CultureInvariant)]
    private static partial Regex GoMain();

    [GeneratedRegex(@"^\s*(pub\s+)?(async\s+)?fn\s+main\(\)", RegexOptions.CultureInvariant)]
    private static partial Regex RustMain();

    [GeneratedRegex(@"\bpublic\s+static\s+void\s+main\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex JavaMain();
}
