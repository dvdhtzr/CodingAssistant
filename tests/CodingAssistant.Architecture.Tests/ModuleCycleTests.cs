using System.Text.RegularExpressions;

namespace CodingAssistant.Architecture.Tests;

/// <summary>Application modules may use each other, but never in a circle (ADR V2-001 §5).</summary>
public sealed partial class ModuleCycleTests
{
    [Fact]
    public void Application_modules_do_not_depend_on_each_other_in_a_circle()
    {
        var root = Path.Combine(Repository.Root, "src", "CodingAssistant.Application");
        var modules = Directory.GetDirectories(root)
            .Where(directory => Path.GetFileName(directory) is not ("bin" or "obj"))
            .ToDictionary(directory => Path.GetFileName(directory), Read, StringComparer.Ordinal);

        var cycle = FindCycle(Uses(modules));

        Assert.True(cycle is null, $"Module cycle: {string.Join(" -> ", cycle ?? [])}");
    }

    [Fact]
    public void The_architecture_document_lists_every_application_module()
    {
        var document = File.ReadAllText(Path.Combine(Repository.Root, "docs", "ARCHITECTURE.md"));
        var section = document[document.IndexOf("## 5. Modules", StringComparison.Ordinal)..document.IndexOf("## 6.", StringComparison.Ordinal)];
        var listed = ModuleRow().Matches(section).Select(match => match.Groups["name"].Value).Order(StringComparer.Ordinal);
        var modules = Directory.GetDirectories(Path.Combine(Repository.Root, "src", "CodingAssistant.Application"))
            .Select(directory => Path.GetFileName(directory))
            .Where(name => name is not ("bin" or "obj"))
            .Order(StringComparer.Ordinal);

        Assert.Equal(modules, listed);
    }

    [Fact]
    public void Application_namespaces_match_their_module_folder()
    {
        var root = Path.Combine(Repository.Root, "src", "CodingAssistant.Application");
        var misplaced = Directory.GetDirectories(root)
            .Where(directory => Path.GetFileName(directory) is not ("bin" or "obj"))
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
                .Where(file => !File.ReadAllText(file).Contains(
                    $"namespace CodingAssistant.Application.{Path.GetFileName(directory)}", StringComparison.Ordinal)))
            .Select(file => Path.GetRelativePath(root, file));

        Assert.Empty(misplaced);
    }

    [Fact]
    public void The_cycle_rule_finds_a_circle_through_a_third_module()
    {
        var uses = Uses(new()
        {
            ["A"] = "public sealed class First { Second next; }",
            ["B"] = "public sealed record Second(Third Next);",
            ["C"] = "public interface Third { First Next { get; } }",
        });

        Assert.Equal("A B C A", string.Join(" ", FindCycle(uses) ?? []));
    }

    [Fact]
    public void The_cycle_rule_accepts_one_way_use_and_ignores_comments()
    {
        var uses = Uses(new()
        {
            ["A"] = "public sealed class First { Second next; }",
            ["B"] = "/// <summary>Used by First.</summary>\npublic sealed record Second;",
        });

        Assert.Null(FindCycle(uses));
    }

    private static string Read(string module) => string.Join('\n',
        Directory.EnumerateFiles(module, "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));

    /// <summary>Finds which modules name a type that another module declares.</summary>
    private static SortedDictionary<string, SortedSet<string>> Uses(Dictionary<string, string> modules)
    {
        var code = modules.ToDictionary(module => module.Key, module => Comment().Replace(module.Value, ""), StringComparer.Ordinal);
        var declared = code.ToDictionary(module => module.Key,
            module => Declaration().Matches(module.Value).Select(match => match.Groups["name"].Value).ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal);
        var uses = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var (module, text) in code)
        {
            var names = Name().Matches(text).Select(match => match.Value).Except(declared[module]).ToHashSet(StringComparer.Ordinal);
            uses[module] = new(declared.Where(other => other.Key != module && other.Value.Overlaps(names))
                .Select(other => other.Key), StringComparer.Ordinal);
        }

        return uses;
    }

    private static string[]? FindCycle(SortedDictionary<string, SortedSet<string>> uses)
    {
        var finished = new HashSet<string>(StringComparer.Ordinal);
        return uses.Keys.Select(module => Visit(module, [])).FirstOrDefault(cycle => cycle is not null);

        string[]? Visit(string module, List<string> path)
        {
            if (path.IndexOf(module) is >= 0 and var start)
            {
                return [.. path[start..], module];
            }

            if (finished.Contains(module))
            {
                return null;
            }

            path.Add(module);
            var cycle = uses[module].Select(next => Visit(next, path)).FirstOrDefault(found => found is not null);
            path.RemoveAt(path.Count - 1);
            finished.Add(module);
            return cycle;
        }
    }

    [GeneratedRegex(@"^\| (?<name>[A-Z]\w+) \| (?!Owns)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ModuleRow();

    [GeneratedRegex("//[^\n]*", RegexOptions.CultureInvariant)]
    private static partial Regex Comment();

    [GeneratedRegex(@"^(public|internal)( (static|sealed|abstract|partial|readonly))* (class|interface|record struct|record|enum|struct|delegate [\w<>?]+) (?<name>\w+)",
        RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Declaration();

    [GeneratedRegex(@"\b[A-Z]\w+", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}
