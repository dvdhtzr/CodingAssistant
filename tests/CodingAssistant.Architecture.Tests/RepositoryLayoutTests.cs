using System.Text.RegularExpressions;

namespace CodingAssistant.Architecture.Tests;

/// <summary>Keeps finished campaign material out of the live tree and live scripts free of dead paths.</summary>
public sealed partial class RepositoryLayoutTests
{
    // Everything an owner runs directly. A one-off campaign script does not belong at the root.
    private static readonly string[] RootScripts =
    [
        "Start-CodingAssistant.cmd", "Test-CodingAssistant.ps1", "start.sh",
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
            .Where(path => !Matches(Path.Combine(Repository.Root, path)))
            .Select(path => $"{Path.GetRelativePath(Repository.Root, script)}: {path}"));

        Assert.Empty(missing);
    }

    [Fact]
    public void Current_documents_link_only_to_existing_files()
    {
        var documents = Directory.EnumerateFiles(Repository.Root, "*.md")
            .Concat(new[] { "docs", "src", "tests" }.SelectMany(directory => Directory.EnumerateFiles(
                Path.Combine(Repository.Root, directory), "*.md", SearchOption.AllDirectories)))
            .Append(Path.Combine(Repository.Root, "archive", "README.md"))
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(GeneratedDirectories.Contains))
            .ToArray();

        var broken = documents.SelectMany(document => RelativeLink().Matches(File.ReadAllText(document))
            .Select(match => match.Groups["path"].Value)
            .Where(path => !Path.Exists(Path.Combine(Path.GetDirectoryName(document)!, path)))
            .Select(path => $"{Path.GetRelativePath(Repository.Root, document)}: {path}"));

        Assert.Empty(broken);
    }

    // A name that ends in a wildcard needs at least one file or directory that starts with it.
    private static bool Matches(string path) => path.EndsWith('*')
        ? Directory.Exists(Path.GetDirectoryName(path)) &&
            Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!, Path.GetFileName(path)).Any()
        : Path.Exists(path);

    // A link target without a scheme, up to any fragment.
    [GeneratedRegex(@"\]\((?![a-z]+:|#)(?<path>[^)\s#]+)(?:#[^)\s]*)?\)")]
    private static partial Regex RelativeLink();

    // A path is recognized by its top-level directory, with either separator, up to its first wildcard.
    [GeneratedRegex(@"(?<![\w./\\-])(?:\.[\\/])?(?:v2|src|tests|tools|scripts|docs|infra|benchmarks)[\\/][\w.\\/-]+\*?")]
    private static partial Regex RepositoryPath();
}
