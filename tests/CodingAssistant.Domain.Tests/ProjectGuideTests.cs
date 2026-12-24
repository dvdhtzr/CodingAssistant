using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class ProjectGuideTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static readonly GuideFile Order = new("src/Order.cs", "namespace Shop;\npublic class Order\n{\n    // TODO: refunds\n}\n");

    private static AtlasImport Import() => AtlasImport.Create(HexId.New(), ProjectId.New(),
        GitHubCommit.Parse("https://github.com/example/Shop", new string('a', 40)), Sha256Hex.Of("source").Value, "Full", 1, 0, "{}", Now);

    private static GuideSection Check(params GuideStatement[] proposed) => GuideRules.Check(GuideSectionKind.Purpose, proposed,
        new Dictionary<string, GuideFile> { [Order.Path] = Order }, [new GuideExcerpt(Order.Path, 1, 4, "")]);

    [Fact]
    public void Facts_name_the_file_and_line_that_show_them()
    {
        var facts = ProjectFactCollector.Collect(
        [
            Order,
            new("Shop.slnx", "<Solution>\n  <Project Path=\"src/Shop.csproj\" />\n</Solution>"),
            new("src/Shop.csproj", "<Project>\n  <PackageReference Include=\"Dapper\" Version=\"2.1.0\" />\n</Project>"),
            new("src/Program.cs", "using System;\n\nvar builder = WebApplication.CreateBuilder(args);"),
            new("tests/OrderTests.cs", "public class OrderTests {}"),
            new("web/package.json", "{\n \"name\": \"shop-web\",\n \"scripts\": {\n  \"start\": \"vite\"\n },\n \"dependencies\": {\n  \"react\": \"19\"\n }\n}"),
            new("tools/requirements.txt", "# comment\nrequests==2.0\n"),
            new("README.md", "# Shop"),
            new(".github/workflows/ci.yml", "on: push"),
        ]);

        Assert.Equal(["C#", "Markdown"], facts.Languages.Select(l => l.Name));
        Assert.Contains(facts.Projects.Items, p => p is { Name: "Shop", Path: "src/Shop.csproj" });
        Assert.Equal(2, facts.Projects.Total); // The solution file is not a project of its own.
        Assert.Contains(facts.Projects.Items, p => p is { Name: "shop-web", Path: "web/package.json" });
        Assert.Equal([("src/Program.cs", 3), ("web/package.json", 4)], facts.EntryPoints.Items.Select(e => (e.Path, e.Line)));
        Assert.Equal([("Dapper", 2), ("requests", 2), ("react", 7)], facts.Dependencies.Items.Select(d => (d.Name, d.Line)));
        Assert.Equal("tests/OrderTests.cs", Assert.Single(facts.Tests.Items).Path);
        Assert.Equal(1, facts.Automation.Total);
        Assert.Equal("README.md", Assert.Single(facts.Documents.Items).Path);
    }

    [Fact]
    public void An_unreadable_manifest_is_a_fact_and_not_a_failure()
    {
        var facts = ProjectFactCollector.Collect([new("package.json", "{ broken"), new("empty/package.json", "")]);

        Assert.Contains("could not be read", Assert.Single(facts.Projects.Items).Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("src/Missing.cs", 1, 2)] // No such file.
    [InlineData("SRC/order.cs", 1, 2)] // Paths are exact.
    [InlineData("src/Order.cs", 0, 2)]
    [InlineData("src/Order.cs", 3, 2)]
    [InlineData("src/Order.cs", 4, 9)] // Past the end of the file.
    [InlineData("src/Order.cs", 5, 5)] // Exists, but was not shown to the model.
    public void A_statement_about_an_unchecked_place_is_left_out(string path, int start, int end)
    {
        var section = Check(new GuideStatement("This is a statement.", path, start, end));

        Assert.Empty(section.Statements);
        Assert.Equal(1, section.LeftOut);
    }

    [Fact]
    public void Repeated_too_short_and_disguised_statements_are_left_out()
    {
        var section = Check(new("An order is  stored\nhere.", Order.Path, 2, 4), new("an order is stored here.", Order.Path, 1, 2),
            new("Short.", Order.Path, 1, 2), new("Reads \u202Ebackwards here.", Order.Path, 1, 2));

        Assert.Equal("An order is stored here.", Assert.Single(section.Statements).Text);
        Assert.Equal(3, section.LeftOut);
    }

    [Fact]
    public void Excerpts_are_bounded_repeatable_and_show_exact_line_numbers()
    {
        var files = Enumerable.Range(0, 60).Select(i => new GuideFile($"src/part{i % 7}/File{i}.cs",
            string.Join('\n', Enumerable.Range(1, 300).Select(n => $"var line{n} = \"{new string('x', 60)}\"; // TODO")))).Append(Order).ToArray();
        var facts = ProjectFactCollector.Collect(files);
        foreach (var kind in Enum.GetValues<GuideSectionKind>())
        {
            var shown = GuideExcerpts.Select(kind, files, facts);

            Assert.NotEmpty(shown);
            Assert.True(shown.Sum(e => e.Text.Length) <= GuideExcerpts.MaxCharacters);
            Assert.Equal(shown, GuideExcerpts.Select(kind, files, facts));
            Assert.All(shown, e => Assert.True(e.Text.Length <= GuideExcerpts.MaxPieceCharacters));
            Assert.All(shown, e => Assert.StartsWith(e.StartLine + "| ", e.Text, StringComparison.Ordinal));
            Assert.All(shown, e => Assert.Equal(e.EndLine - e.StartLine + 1, e.Text.Count(c => c == '\n')));
        }
    }

    [Fact]
    public void A_guide_saves_its_parts_once_and_in_order_and_ends_once()
    {
        var guide = ProjectGuide.Start(Import(), "local:9b", null, Now);
        Assert.Throws<DomainException>(() => guide.Save(new GuideSection(GuideSectionKind.Questions, [], 0, true), Now));
        Assert.Throws<DomainException>(() => guide.Finish(Now));

        guide.Save(Check(new GuideStatement("Orders are kept here.", Order.Path, 2, 4)), Now);
        guide.Interrupt(Now);
        guide.Fail("LATE", Now);

        Assert.Equal((ProjectGuideStatus.Interrupted, null), (guide.Status, guide.ErrorCode));
        Assert.Equal("Orders are kept here.", Assert.Single(Assert.Single(guide.Sections).Statements).Text);
        Assert.Throws<DomainException>(() => guide.Save(new GuideSection(GuideSectionKind.Structure, [], 0, true), Now));
    }

    [Fact]
    public void A_guide_without_one_checked_statement_is_a_failure()
    {
        var guide = ProjectGuide.Start(Import(), "local:9b", null, Now);
        foreach (var kind in Enum.GetValues<GuideSectionKind>())
        {
            guide.Save(new GuideSection(kind, [], 2, true), Now);
        }

        guide.Finish(Now);

        Assert.Equal((ProjectGuideStatus.Failed, "MODEL_OUTPUT_REJECTED"), (guide.Status, guide.ErrorCode));
    }

    [Fact]
    public void A_risks_part_saved_by_an_earlier_version_is_not_shown_and_the_others_keep_their_names()
    {
        var import = Import();
        var guide = ProjectGuide.Start(import, "local:9b", null, Now);
        static string Part(int kind, string text) =>
            $$"""{"kind":{{kind}},"statements":[{"text":"{{text}}","path":"src/Order.cs","startLine":2,"endLine":4}],"leftOut":0,"answered":true}""";
        typeof(ProjectGuide).GetProperty(nameof(ProjectGuide.SectionsJson))!.SetValue(guide,
            "[" + string.Join(',', Part(0, "Keeps orders."), Part(1, "One class."), Part(2, "To change it."), Part(3, "A wrong warning."), Part(4, "Is it used?")) + "]");

        var text = GuideDocument.Markdown(import, ProjectFactCollector.Collect([Order]), RunPlanner.Read([Order]), guide);

        Assert.Equal(Enum.GetValues<GuideSectionKind>(), guide.Sections.Select(s => s.Kind));
        Assert.Contains("## Open questions\n\n- Is it used?", text, StringComparison.Ordinal);
        Assert.DoesNotContain("wrong warning", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_with_a_result_says_what_happened_and_keeps_the_projects_words_inert()
    {
        var import = Import();
        var guide = ProjectGuide.Start(import, "local:9b", null, Now);
        var result = new GuideRunResult(Now, false, ["web: start worked, its first page is called <img src=x> [a](https://evil.example)"]);

        var text = GuideDocument.Markdown(import, ProjectFactCollector.Collect([Order]), RunPlanner.Read([Order]), guide, result);

        Assert.DoesNotContain("Not built or run", text, StringComparison.Ordinal);
        Assert.Contains("## What happened in the containers\n\nNot every step worked on ", text, StringComparison.Ordinal);
        Assert.Contains("- web: start worked, its first page is called \\<img src=x\\>", text, StringComparison.Ordinal);
        Assert.DoesNotContain("https://evil.example", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_names_the_commit_says_nothing_was_run_and_keeps_text_inert()
    {
        var import = Import();
        var guide = ProjectGuide.Start(import, "local:9b", null, Now);
        guide.Save(Check(new GuideStatement("See ![x](https://evil.example/a.png) <script>alert(1)</script> www.evil.example", Order.Path, 2, 4)), Now);

        var text = GuideDocument.Markdown(import, ProjectFactCollector.Collect([Order]), RunPlanner.Read([Order]), guide);

        Assert.Contains("Not built or run", text, StringComparison.Ordinal);
        Assert.Contains("This guide is not complete", text, StringComparison.Ordinal);
        Assert.Contains(import.CommitSha, text, StringComparison.Ordinal);
        Assert.Contains("src/Order.cs, lines 2 to 4", text, StringComparison.Ordinal);
        Assert.DoesNotContain("https://evil.example", text, StringComparison.Ordinal);
        Assert.DoesNotContain("www.evil.example", text, StringComparison.Ordinal);
        Assert.DoesNotContain("![", text.Replace("\\!\\[", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("\\<script\\>", text, StringComparison.Ordinal);
    }
}
