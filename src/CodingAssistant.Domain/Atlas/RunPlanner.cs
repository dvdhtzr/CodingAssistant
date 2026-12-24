using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodingAssistant.Domain.Atlas;

/// <summary>
/// Reads a <see cref="RunPlan"/> from the saved text of an imported commit. No project file is evaluated and nothing is
/// started. Patterns are matched line by line in linear time, because imported text is not trusted.
/// </summary>
public static class RunPlanner
{
    public const int MaxParts = 40;

    private const int MaxNameLength = 100;

    // Files whose own project type the app can name, but not run yet.
    private static readonly Dictionary<string, string> OtherTools = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pyproject.toml"] = "Python",
        ["requirements.txt"] = "Python",
        ["pom.xml"] = "Java",
        ["go.mod"] = "Go",
        ["Cargo.toml"] = "Rust",
    };

    private static readonly Dictionary<string, string> KnownPorts = new(StringComparer.Ordinal)
    {
        ["11434"] = "Ollama",
        ["5432"] = "PostgreSQL",
        ["3306"] = "MySQL",
        ["1433"] = "SQL Server",
        ["6379"] = "Redis",
        ["27017"] = "MongoDB",
    };

    private static readonly Dictionary<string, string> ServerPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Npgsql"] = "PostgreSQL",
        ["Npgsql.EntityFrameworkCore.PostgreSQL"] = "PostgreSQL",
        ["pg"] = "PostgreSQL",
        ["MySqlConnector"] = "MySQL",
        ["Pomelo.EntityFrameworkCore.MySql"] = "MySQL",
        ["mysql2"] = "MySQL",
        ["Microsoft.Data.SqlClient"] = "SQL Server",
        ["Microsoft.EntityFrameworkCore.SqlServer"] = "SQL Server",
        ["mssql"] = "SQL Server",
        ["StackExchange.Redis"] = "Redis",
        ["redis"] = "Redis",
        ["ioredis"] = "Redis",
        ["MongoDB.Driver"] = "MongoDB",
        ["mongodb"] = "MongoDB",
        ["mongoose"] = "MongoDB",
    };

    public static RunPlan Read(IEnumerable<GuideFile> source)
    {
        var files = source.Where(f => f.Lines.Count > 0).OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        var byPath = files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var parts = new List<RunPart>();
        foreach (var file in files)
        {
            if (Path.GetExtension(file.Path).ToLowerInvariant() is ".csproj" or ".fsproj")
            {
                parts.Add(DotNet(file, byPath));
            }
            else if (file.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase))
            {
                parts.Add(Node(file, byPath));
            }
            else if (OtherTools.TryGetValue(file.Name, out var tool) &&
                !(file.Name.Equals("requirements.txt", StringComparison.OrdinalIgnoreCase) && byPath.ContainsKey(Beside(file, "pyproject.toml"))))
            {
                parts.Add(new RunPart(FolderName(file), RunPartRole.Program, tool, 0, null, null, null, null,
                    [new RunNote(true, "The app can't run " + tool + " projects yet.", file.Path, 1)], file.Path, 1));
            }
        }

        AddPlainPages(files, parts);
        var ordered = parts.OrderBy(p => p.Role).ThenBy(p => p.Path, StringComparer.Ordinal).ToArray();
        return new RunPlan(OutlookOf(ordered), ordered.Length, [.. ordered.Take(MaxParts)], OtherPrograms(files));
    }

    private static RunOutlook OutlookOf(IReadOnlyList<RunPart> parts)
    {
        var useful = parts.Where(p => p.Role != RunPartRole.Library).ToArray();
        return useful.Length == 0 ? RunOutlook.NothingFound
            : useful.All(p => p.Stopped) ? RunOutlook.NotYet
            : useful.Any(p => p.Stopped) ? RunOutlook.Partly
            : RunOutlook.Possible;
    }

    private static RunPart DotNet(GuideFile file, IReadOnlyDictionary<string, GuideFile> files)
    {
        var notes = new List<RunNote>();
        var (frameworks, from, line) = Frameworks(file, files);
        // With several targets, one that works in a container is enough.
        var usable = frameworks.FirstOrDefault(f => !f.Contains('-') && !OldFramework.IsMatch(f));
        if (frameworks.Length > 0 && usable is null)
        {
            var old = frameworks.Any(f => OldFramework.IsMatch(f));
            notes.Add(new RunNote(true, old
                ? "It is written for the old .NET Framework, which only runs on Windows. Containers here use Linux."
                : "It is written for one system only (" + Short(frameworks[0]) + "). Containers here use Linux.", from.Path, line));
        }
        else if (LineOf(file, WindowsDesktop) is > 0 and var desktop)
        {
            notes.Add(new RunNote(true, "It is a desktop program for Windows. Containers here use Linux and have no screen.", file.Path, desktop));
        }

        var test = file.Lines.Any(ProjectFactCollector.IsTestPackage);
        var web = LineOf(file, WebSdk) > 0;
        var role = test ? RunPartRole.Tests
            : web ? RunPartRole.Web
            : LineOf(file, ProgramOutput) > 0 ? RunPartRole.Program
            : RunPartRole.Library;
        if (test && LineOf(file, OwnContainers) is > 0 and var containers)
        {
            notes.Add(new RunNote(false, "Some tests start Docker containers of their own. Those tests can't work inside a container.",
                file.Path, containers));
        }

        var path = Quoted(file.Path);
        return new RunPart(Short(Path.GetFileNameWithoutExtension(file.Name)), role, ToolOf(usable ?? frameworks.FirstOrDefault()),
            file.Lines.Sum(l => ProjectFactCollector.PackageReferencePattern.Count(l)), "dotnet build " + path,
            test ? "dotnet test " + path : null, role is RunPartRole.Web or RunPartRole.Program ? "dotnet run --project " + path : null,
            web && files.TryGetValue(Beside(file, "Properties/launchSettings.json"), out var launch) ? PortIn(launch, LaunchPort) : null,
            notes, file.Path, 1);
    }

    /// <summary>The target frameworks from the project file, or from the closest shared settings file above it.</summary>
    private static (string[] Names, GuideFile From, int Line) Frameworks(GuideFile file, IReadOnlyDictionary<string, GuideFile> files)
    {
        var folder = Folder(file.Path);
        for (var from = file; ;)
        {
            if (LineOf(from, TargetFramework) is > 0 and var line)
            {
                var names = TargetFramework.Match(from.Lines[line - 1]).Groups["names"].Value
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return ([.. names.Where(n => !n.Contains('$'))], from, line);
            }

            GuideFile? shared = null;
            while (shared is null && folder is not null)
            {
                files.TryGetValue(folder + "Directory.Build.props", out shared);
                folder = Parent(folder);
            }

            if (shared is null)
            {
                return ([], file, 1);
            }

            from = shared;
        }
    }

    private static string ToolOf(string? framework) =>
        framework is not null && ModernFramework.Match(framework) is { Success: true } match ? ".NET " + match.Groups["version"].Value
        : framework is not null ? ".NET (" + Short(framework) + ")"
        : ".NET, version not found";

    private static RunPart Node(GuideFile file, IReadOnlyDictionary<string, GuideFile> files)
    {
        JsonDocument json;
        try
        {
            json = JsonDocument.Parse(file.Content);
        }
        catch (JsonException)
        {
            return new RunPart(FolderName(file), RunPartRole.Program, "Node.js", 0, null, null, null, null,
                [new RunNote(true, "Its package.json could not be read.", file.Path, 1)], file.Path, 1);
        }

        using (json)
        {
            var root = json.RootElement;
            var scripts = Texts(root, "scripts");
            var packages = Texts(root, "dependencies").Concat(Texts(root, "devDependencies")).Select(p => p.Name)
                .Distinct(StringComparer.Ordinal).ToArray();
            var start = new[] { "dev", "start", "serve" }.FirstOrDefault(name => scripts.Any(s => s.Name == name));
            // npm writes this placeholder into every new package. It always fails.
            var test = scripts.Any(s => s.Name == "test" && !s.Value.Contains("no test specified", StringComparison.Ordinal));
            var vite = packages.Contains("vite");
            var web = vite || packages.Any(p => p is "next" or "react-scripts" or "nuxt" or "express" or "fastify" or "@angular/core");
            var notes = new List<RunNote>();
            if (packages.Length > 0 && !files.ContainsKey(Beside(file, "package-lock.json")))
            {
                notes.Add(new RunNote(false, "The app read no package-lock.json here, so the exact package versions are not known.",
                    file.Path, 1));
            }

            var name = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("name", out var given) &&
                given.ValueKind == JsonValueKind.String ? Short(given.GetString()!) : "";
            var role = start is null ? test ? RunPartRole.Tests : RunPartRole.Library : web ? RunPartRole.Web : RunPartRole.Program;
            var engine = Texts(root, "engines").FirstOrDefault(e => e.Name == "node").Value;
            return new RunPart(name.Length == 0 ? FolderName(file) : name, role,
                engine is not null && EngineVersion.IsMatch(engine) ? "Node.js " + engine : "Node.js", packages.Length,
                scripts.Any(s => s.Name == "build") ? "npm run build" : null, test ? "npm test" : null,
                start is null ? null : "npm run " + start, start is not null && vite ? VitePort(file, files) : null, notes, file.Path, 1);
        }
    }

    private static int VitePort(GuideFile manifest, IReadOnlyDictionary<string, GuideFile> files)
    {
        foreach (var name in new[] { "vite.config.ts", "vite.config.js", "vite.config.mjs" })
        {
            if (files.TryGetValue(Beside(manifest, name), out var config) && PortIn(config, ConfiguredPort) is { } port)
            {
                return port;
            }
        }

        return 5173; // Vite's own default.
    }

    /// <summary>The text properties of an object inside the manifest; empty when it is missing or something else.</summary>
    private static (string Name, string Value)[] Texts(JsonElement root, string property) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(property, out var group) && group.ValueKind == JsonValueKind.Object
            ? [.. group.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).Select(p => (p.Name, p.Value.GetString()!))]
            : [];

    /// <summary>Web pages that belong to no other part, so a browser can open them as they are.</summary>
    private static void AddPlainPages(IReadOnlyList<GuideFile> files, List<RunPart> parts)
    {
        var taken = parts.Select(p => Folder(p.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var page in files.Where(f => f.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Path.Count(c => c == '/')).ThenBy(f => f.Path, StringComparer.Ordinal))
        {
            var folder = Folder(page.Path);
            var inside = false;
            for (var above = folder; above is not null && !inside; above = Parent(above))
            {
                inside = taken.Contains(above);
            }

            if (!inside && !ProjectFactCollector.IsTest(page.Path))
            {
                taken.Add(folder);
                parts.Add(new RunPart(FolderName(page), RunPartRole.Web, "No tools needed", 0, null, null, null, null, [], page.Path, 1));
            }
        }
    }

    /// <summary>Other programs the project talks to, each named once, at the first place that shows it.</summary>
    private static List<RunNote> OtherPrograms(IReadOnlyList<GuideFile> files)
    {
        var found = new Dictionary<string, RunNote>(StringComparer.Ordinal);
        // Settings come first, because they are the place an owner would change.
        foreach (var file in files.Where(f => !ProjectFactCollector.IsTest(f.Path)).OrderBy(f => IsSettings(f) ? 0 : 1))
        {
            var manifest = file.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase);
            var project = Path.GetExtension(file.Path).ToLowerInvariant() is ".csproj" or ".fsproj";
            if (!manifest && !project && !IsSettings(file) && !ProjectFactCollector.IsCode(file.Path))
            {
                continue;
            }

            for (var i = 0; i < file.Lines.Count; i++)
            {
                var name = project ? ProjectFactCollector.PackageReferencePattern.Match(file.Lines[i]).Groups["name"].Value
                    : manifest ? JsonName.Match(file.Lines[i]).Groups["name"].Value
                    : LocalAddress.Match(file.Lines[i]).Groups["port"].Value;
                if (name.Length > 0 && (project || manifest ? ServerPackages : KnownPorts).TryGetValue(name, out var program))
                {
                    found.TryAdd(program, new RunNote(false, "It mentions " + program +
                        ", a separate program. That is not part of the container, so what needs it won't work at first.", file.Path, i + 1));
                }
            }
        }

        return [.. found.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Value)];
    }

    private static bool IsSettings(GuideFile file) =>
        file.Name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) && file.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private static int LineOf(GuideFile file, Regex pattern)
    {
        for (var i = 0; i < file.Lines.Count; i++)
        {
            if (pattern.IsMatch(file.Lines[i]))
            {
                return i + 1;
            }
        }

        return 0;
    }

    private static int? PortIn(GuideFile file, Regex pattern) =>
        LineOf(file, pattern) is > 0 and var line && int.TryParse(pattern.Match(file.Lines[line - 1]).Groups["port"].Value,
            NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and <= 65535 ? port : null;

    /// <summary>The folder of a path with its final slash; empty for the top folder.</summary>
    private static string Folder(string path) => path[..(path.LastIndexOf('/') + 1)];

    private static string? Parent(string folder) => folder.Length == 0 ? null : Folder(folder[..^1]);

    private static string Beside(GuideFile file, string name) => Folder(file.Path) + name;

    private static string FolderName(GuideFile file) => file.Path.Split('/') is { Length: > 1 } parts ? Short(parts[^2]) : "(top folder)";

    private static string Quoted(string path) => path.Contains(' ') ? "\"" + path + "\"" : path;

    private static string Short(string value)
    {
        var clean = string.Concat(value.Where(c => !char.IsControl(c))).Trim();
        return clean.Length <= MaxNameLength ? clean : clean[..MaxNameLength];
    }

    private const RegexOptions Linear = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    private static readonly Regex TargetFramework = new(@"<TargetFrameworks?>(?<names>[^<]+)</TargetFrameworks?>", Linear);

    private static readonly Regex OldFramework = new(@"^net[1-4][0-9]*$", Linear);

    private static readonly Regex ModernFramework = new(@"^net(coreapp)?(?<version>[0-9]{1,2}\.[0-9])$", Linear);

    private static readonly Regex WindowsDesktop = new(@"<Use(WPF|WindowsForms)>\s*true|<OutputType>\s*WinExe", Linear | RegexOptions.IgnoreCase);

    private static readonly Regex WebSdk = new(@"Sdk\s*=\s*""Microsoft\.NET\.Sdk\.(Web|BlazorWebAssembly)""", Linear);

    private static readonly Regex ProgramOutput = new(@"<OutputType>\s*(Win)?Exe\s*<|Sdk\s*=\s*""Microsoft\.NET\.Sdk\.Worker""", Linear | RegexOptions.IgnoreCase);

    private static readonly Regex OwnContainers = new(@"Include\s*=\s*""Testcontainers", Linear);

    private static readonly Regex LaunchPort = new(@"""applicationUrl"".*http://[^:/;""]+:(?<port>[0-9]{2,5})", Linear);

    private static readonly Regex ConfiguredPort = new(@"^\s*port\s*:\s*(?<port>[0-9]{2,5})", Linear);

    private static readonly Regex EngineVersion = new(@"^[0-9.^~<>=| x*-]{1,30}$", Linear);

    private static readonly Regex JsonName = new(@"^\s*""(?<name>[^""]+)""\s*:", Linear);

    private static readonly Regex LocalAddress = new(@"\b(localhost|127\.0\.0\.1|host\.docker\.internal):(?<port>[0-9]{2,5})\b", Linear);
}
