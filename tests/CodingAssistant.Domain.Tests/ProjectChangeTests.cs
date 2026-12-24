using System.Diagnostics;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Changes;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class ProjectChangeTests
{
    private const string Path = "src/Order.cs";

    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    private static Dictionary<string, GuideFile> Files(string content = "one\ntwo\nthree\ntwo\n", string path = Path) =>
        new() { [path] = new GuideFile(path, content) };

    private static string? Problem(string path, string oldText, string newText) => ChangeRules.Apply([new(path, oldText, newText)], Files()).Problem;

    [Fact]
    public void An_edit_counts_only_when_its_old_text_is_there_exactly_once()
    {
        Assert.Equal("one\n2\nthree\ntwo\n", Assert.Single(ChangeRules.Apply([new(Path, "one\ntwo", "one\n2")], Files()).Files).After);
        Assert.Contains("more than once", Problem(Path, "two", "2"), StringComparison.Ordinal);
        Assert.Contains("not in the file", Problem(Path, "four", "4"), StringComparison.Ordinal);
        Assert.Contains("not in the file", Problem(Path, "", "4"), StringComparison.Ordinal);
        Assert.Contains("change nothing", Problem(Path, "one", "one"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../outside.cs")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/x.cs")]
    [InlineData("a\\b.cs")]
    [InlineData("a//b.cs")]
    [InlineData(".github/workflows/ci.yml")]
    [InlineData("sub/.gitattributes")]
    [InlineData(".git/hooks/pre-commit")]
    [InlineData("web/package-lock.json")]
    [InlineData("NuGet.config")]
    [InlineData("SRC/order.cs")]
    [InlineData("a\n+++ b/c.cs")]
    public void Some_paths_are_never_changed(string path) => Assert.NotNull(Problem(path, "", "text"));

    [Theory]
    [InlineData("a\u202Eb")]
    [InlineData("a\u200Bb")]
    [InlineData("a\u0007b")]
    public void Text_that_cannot_be_seen_is_refused(string text) => Assert.Contains("cannot be seen", Problem(Path, "one", text), StringComparison.Ordinal);

    [Fact]
    public void Limits_hold_for_the_whole_change()
    {
        var many = Enumerable.Range(0, ChangeRules.MaxFiles + 1).Select(i => new ChangeEdit($"new/{i}.cs", "", "x")).ToArray();

        Assert.Contains("at most", ChangeRules.Apply(many, Files()).Problem, StringComparison.Ordinal);
        Assert.NotNull(ChangeRules.Apply([], Files()).Problem);
        Assert.NotNull(Problem(Path, "one", new string('x', ChangeRules.MaxEditCharacters + 1)));
    }

    /// <summary>Git itself reads the patch and must arrive at the same files.</summary>
    [Fact]
    public async Task Git_applies_the_patch_and_gets_the_same_files()
    {
        var numbers = string.Concat(Enumerable.Range(1, 60).Select(i => $"line {i}\n"));
        var files = new Dictionary<string, GuideFile>
        {
            ["a/long.txt"] = new("a/long.txt", numbers),
            ["windows.txt"] = new("windows.txt", "first\r\nsecond\r\nthird"),
            ["gone.txt"] = new("gone.txt", "only\n"),
        };
        var changed = ChangeRules.Apply(
        [
            new("a/long.txt", "line 3\n", "line three\nand more\n"), new("a/long.txt", "line 9\n", ""), new("a/long.txt", "line 40\nline 41\n", "line 41\n"),
            new("a/long.txt", "line 60\n", "line 60\nend"), new("windows.txt", "second\nthird", "2nd\nthird\nfourth"), new("gone.txt", "only\n", ""),
            new("new/file.cs", "", "class New;"),
        ], files).Files;
        var folder = Directory.CreateTempSubdirectory("ca-patch-");
        try
        {
            foreach (var file in files.Values)
            {
                var path = System.IO.Path.Combine(folder.FullName, file.Path);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, file.Content, TestContext.Current.CancellationToken);
            }

            await File.WriteAllTextAsync(System.IO.Path.Combine(folder.FullName, "change.patch"), UnifiedPatch.Write(changed), TestContext.Current.CancellationToken);
            using var git = Process.Start(new ProcessStartInfo("git", "-c core.autocrlf=false apply --whitespace=nowarn change.patch")
            {
                WorkingDirectory = folder.FullName,
                RedirectStandardError = true,
                Environment = { ["GIT_CEILING_DIRECTORIES"] = folder.Parent!.FullName },
            })!;
            var error = await git.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await git.WaitForExitAsync(TestContext.Current.CancellationToken);

            Assert.Equal((0, ""), (git.ExitCode, error));
            Assert.Equal(4, changed.Count);
            foreach (var file in changed)
            {
                Assert.Equal(file.After, await File.ReadAllTextAsync(System.IO.Path.Combine(folder.FullName, file.Path), TestContext.Current.CancellationToken));
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void The_model_reads_small_files_whole_and_the_fitting_lines_of_large_ones()
    {
        var large = new GuideFile("big.cs", string.Concat(Enumerable.Range(1, 5000).Select(i => i == 4000 ? "void ExportLesson() { }\n" : $"int value{i} = {i};\n")));
        var small = new GuideFile("small.cs", "class Small;\n");

        var shown = ChangeExcerpts.Of("The export of a lesson fails: ExportLesson", [small, large]);

        Assert.Equal("class Small;\n", Assert.Single(shown, e => e.Path == "small.cs").Text);
        Assert.Contains(shown, e => e.Path == "big.cs" && e.Text.Contains("ExportLesson", StringComparison.Ordinal));
        Assert.True(shown.Sum(e => e.Text.Length) <= ChangeExcerpts.MaxCharacters);
        var lines = shown.Where(e => e.Path == "big.cs").SelectMany(e => Enumerable.Range(e.StartLine, e.EndLine - e.StartLine + 1)).ToArray();
        Assert.Equal(lines.Length, lines.Distinct().Count());
        Assert.Equal(["big.cs", "small.cs"], ChangeExcerpts.Candidates("ExportLesson", [small, large]).Select(f => f.Path));
    }

    [Fact]
    public void A_stopped_change_saves_no_late_proposal()
    {
        var import = AtlasImport.Create(HexId.New(), ProjectId.New(), new GitHubCommit("a", "b", new string('a', 40)), new string('b', 64), "Full", 1, 0, "{}", Now);
        var change = ProjectChange.Start(import, "  Show the date.  ", "local:9b", null, Now);
        change.Interrupt(Now);

        Assert.Equal("Show the date.", change.Request);
        Assert.Throws<DomainException>(() => change.Propose("It shows the date.", [new(Path, "one", "1")], Files(), Now));
        Assert.Null(change.Patch);
        Assert.Throws<DomainException>(() => ProjectChange.Start(import, "short", "local:9b", null, Now));
    }
}
