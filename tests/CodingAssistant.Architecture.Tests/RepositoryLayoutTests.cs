using System.Text.RegularExpressions;

namespace CodingAssistant.Architecture.Tests;

/// <summary>Keeps finished campaign material out of the live tree and live scripts free of dead paths.</summary>
public sealed partial class RepositoryLayoutTests
{
    // Everything an owner runs directly. A one-off campaign script does not belong at the root.
    private static readonly string[] RootScripts =
    [
        "Copy-CodingAssistant-Token.cmd", "Start-CodingAssistant.cmd", "Test-CodingAssistant.ps1", "start.sh",
    ];

    private static readonly string[] ScriptExtensions = [".ps1", ".cmd", ".sh"];

    private static readonly string[] GeneratedDirectories = ["bin", "obj", "node_modules", "wwwroot"];

    [Fact]
    public void Repository_root_holds_only_the_supported_scripts()
    {
        var scripts = Directory.EnumerateFiles(Repository.Root)
            .Where(file => ScriptExtensions.Contains(Path.GetExtension(file)))
            .Select(file => Path.GetFileName(file))
            .Order(StringComparer.Ordinal);

        Assert.Equal(RootScripts.Order(StringComparer.Ordinal), scripts);
    }

    [Fact]
    public void Scripts_and_workflows_refer_only_to_existing_files()
    {
        var scripts = Directory.EnumerateFiles(Repository.Root)
            .Concat(Directory.EnumerateFiles(Path.Combine(Repository.Root, "scripts"), "*", SearchOption.AllDirectories))
            .Where(file => ScriptExtensions.Contains(Path.GetExtension(file)))
            .Concat(Directory.EnumerateFiles(Path.Combine(Repository.Root, ".github", "workflows"), "*.yml"))
            .ToArray();
        Assert.NotEmpty(scripts);

        var missing = scripts.SelectMany(script => RepositoryPath().Matches(File.ReadAllText(script))
            .Select(match => match.Value.Replace('\\', '/').TrimEnd('.', '/'))
            .Where(path => !path.Split('/').Any(GeneratedDirectories.Contains))
            .Where(path => !Path.Exists(Path.Combine(Repository.Root, path)))
            .Select(path => $"{Path.GetRelativePath(Repository.Root, script)}: {path}"));

        Assert.Empty(missing);
    }

    // A path is recognized by its top-level directory, with either separator.
    [GeneratedRegex(@"(?<![\w./\\-])(?:\.[\\/])?(?:v2|src|tests|tools|scripts|docs|infra|benchmarks)[\\/][\w.\\/-]+")]
    private static partial Regex RepositoryPath();
}
