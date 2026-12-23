using CodingAssistant.Domain.Atlas;

namespace CodingAssistant.Domain.Tests;

public sealed class RunPlannerTests
{
    private const string WebProject = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <TargetFramework>net10.0</TargetFramework>\n" +
        "  <PackageReference Include=\"Dapper\" Version=\"2.1.0\" />\n</Project>";

    private static GuideFile Project(string body) => new("App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n" + body + "\n</Project>");

    private static RunPart Only(params GuideFile[] files) => Assert.Single(RunPlanner.Read(files).Parts);

    [Fact]
    public void A_project_with_an_api_a_web_part_and_tests_is_described_part_by_part()
    {
        var plan = RunPlanner.Read(
        [
            new("Shop.Api/Shop.Api.csproj", WebProject),
            new("Shop.Api/Properties/launchSettings.json", "{\n \"applicationUrl\": \"https://localhost:7137;http://localhost:5174\"\n}"),
            new("Shop.Api/appsettings.json", "{\n \"Endpoint\": \"http://localhost:11434/v1\"\n}"),
            new("Shop.Core/Shop.Core.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n<TargetFramework>net10.0</TargetFramework>\n</Project>"),
            new("Shop.Tests/Shop.Tests.csproj",
                "<Project Sdk=\"Microsoft.NET.Sdk\">\n<TargetFramework>net10.0</TargetFramework>\n<PackageReference Include=\"Microsoft.NET.Test.Sdk\" />\n</Project>"),
            new("web/package.json", """{ "name": "web", "scripts": { "dev": "vite", "build": "vite build" }, "devDependencies": { "vite": "8" } }"""),
            new("web/package-lock.json", "{}"),
            new("web/vite.config.ts", "export default {\n  server: {\n    port: 5180,\n  },\n}"),
            new("web/index.html", "<html></html>"),
        ]);

        Assert.Equal(RunOutlook.Possible, plan.Outlook);
        Assert.Equal([("Shop.Api", RunPartRole.Web), ("web", RunPartRole.Web), ("Shop.Tests", RunPartRole.Tests), ("Shop.Core", RunPartRole.Library)],
            plan.Parts.Select(p => (p.Name, p.Role)));
        var (api, web, tests) = (plan.Parts[0], plan.Parts[1], plan.Parts[2]);
        Assert.Equal((".NET 10.0", 1, 5174, "dotnet run --project Shop.Api/Shop.Api.csproj"), (api.Tool, api.Packages, api.Port, api.Start));
        Assert.Equal(("Node.js", 5180, "npm run dev", "npm run build"), (web.Tool, web.Port, web.Start, web.Build));
        Assert.Equal(("dotnet test Shop.Tests/Shop.Tests.csproj", null), (tests.Test, tests.Start));
        Assert.All(plan.Parts, p => Assert.Empty(p.Notes));
        var ollama = Assert.Single(plan.Notes);
        Assert.Equal((false, "Shop.Api/appsettings.json", 2), (ollama.Stops, ollama.Path, ollama.Line));
        Assert.Contains("Ollama", ollama.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<TargetFramework>net48</TargetFramework><OutputType>Exe</OutputType>")]
    [InlineData("<TargetFramework>net10.0-windows</TargetFramework><OutputType>Exe</OutputType>")]
    [InlineData("<TargetFramework>net10.0</TargetFramework>\n<OutputType>WinExe</OutputType>\n<UseWPF>true</UseWPF>")]
    public void A_program_that_needs_windows_is_said_to_be_stopped(string body)
    {
        var plan = RunPlanner.Read([Project(body)]);

        Assert.Equal(RunOutlook.NotYet, plan.Outlook);
        Assert.Contains("Containers here use Linux", Assert.Single(Assert.Single(plan.Parts).Notes, n => n.Stops).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void One_usable_target_is_enough_and_a_shared_setting_is_found()
    {
        var several = Only(Project("<TargetFrameworks>net48;net8.0</TargetFrameworks><OutputType>Exe</OutputType>"));
        var shared = Only(new("src/App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>"),
            new("Directory.Build.props", "<Project>\n<TargetFramework>net9.0</TargetFramework>\n</Project>"));
        var unknown = Only(Project(""));

        Assert.Equal((".NET 8.0", false), (several.Tool, several.Stopped));
        Assert.Equal(".NET 9.0", shared.Tool);
        Assert.Equal(".NET, version not found", unknown.Tool);
    }

    [Fact]
    public void Other_languages_are_named_and_said_to_be_not_possible_yet()
    {
        var plan = RunPlanner.Read([new("tool/pyproject.toml", "[project]"), new("tool/requirements.txt", "flask"), Project("<OutputType>Exe</OutputType>")]);

        Assert.Equal(RunOutlook.Partly, plan.Outlook);
        Assert.Equal(["App", "tool"], plan.Parts.Select(p => p.Name));
        Assert.Equal("The app can't run Python projects yet.", Assert.Single(plan.Parts[1].Notes).Text);
    }

    [Fact]
    public void Plain_pages_count_once_and_only_when_no_other_part_owns_them()
    {
        var plain = RunPlanner.Read([new("index.html", "<html>"), new("help/index.html", "<html>")]);
        var owned = RunPlanner.Read([new("App/App.csproj", WebProject), new("App/wwwroot/index.html", "<html>")]);

        Assert.Equal("index.html", Assert.Single(plain.Parts).Path);
        Assert.Equal("App/App.csproj", Assert.Single(owned.Parts).Path);
    }

    [Fact]
    public void A_node_part_warns_about_a_missing_lock_and_ignores_the_placeholder_test()
    {
        var part = Only(new GuideFile("package.json",
            """{ "scripts": { "test": "echo \"Error: no test specified\" && exit 1", "start": "node a.js" }, "dependencies": { "pg": "8" } }"""));
        var broken = Only(new GuideFile("package.json", "{ broken"));

        Assert.Equal((null, "npm run start", RunPartRole.Program), (part.Test, part.Start, part.Role));
        Assert.Contains("package-lock.json", Assert.Single(part.Notes).Text, StringComparison.Ordinal);
        Assert.True(broken.Stopped);
        Assert.Equal(RunOutlook.NothingFound, RunPlanner.Read([new("notes.md", "hello")]).Outlook);
    }

    [Fact]
    public void Odd_shapes_and_very_long_lines_are_read_without_failing()
    {
        foreach (var json in new[] { "[]", "null", "3", "{\"scripts\":[],\"dependencies\":\"x\",\"engines\":3,\"name\":{}}" })
        {
            Assert.Equal("(top folder)", Only(new GuideFile("package.json", json)).Name);
        }

        var hostile = string.Concat(Enumerable.Repeat("<TargetFramework>\"applicationUrl\"http://localhost:", 4000));
        Assert.Single(RunPlanner.Read([Project(hostile), new("App/Properties/launchSettings.json", hostile), new("App/a.cs", hostile)]).Parts);
    }

    [Fact]
    public void Only_the_first_parts_are_listed_and_all_are_counted()
    {
        var plan = RunPlanner.Read(Enumerable.Range(0, RunPlanner.MaxParts + 5).Select(i => new GuideFile($"p{i:00}/p.csproj", WebProject)));

        Assert.Equal((RunPlanner.MaxParts + 5, RunPlanner.MaxParts), (plan.TotalParts, plan.Parts.Count));
    }
}
