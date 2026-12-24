using System.IO.Compression;
using System.Text;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Execution;

namespace CodingAssistant.Infrastructure.Tests;

/// <summary>
/// Hand-written projects for the containers. Each one's fingerprint is in <c>allowed_repositories.json</c>, so a change
/// here needs a new entry there.
/// </summary>
internal static class RepositoryRunSamples
{
    public static readonly string[] Names = ["working", "broken", "escaping", "starting"];

    private const string TestProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.11.0" />
            <PackageReference Include="xunit" Version="2.9.3" />
            <PackageReference Include="xunit.runner.visualstudio" Version="4.0.1" />
          </ItemGroup>
        </Project>
        """;

    private const string WebProject = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
        </Project>
        """;

    private const string WebPackage = """
        {
          "name": "sample-web",
          "scripts": { "build": "node build.js", "test": "node --test" },
          "dependencies": { "react": "19.3.1" }
        }
        """;

    public static IReadOnlyDictionary<string, string> Files(string name) => (name switch
    {
        "working" => new Dictionary<string, string>
        {
            ["Sum.Tests/Sum.Tests.csproj"] = TestProject,
            ["Sum.Tests/SumTests.cs"] = """
                using Xunit;
                public class SumTests
                {
                    [Fact] public void Adds() => Assert.Equal(3, 1 + 2);
                    [Fact] public void Subtracts() => Assert.Equal(1, 3 - 2);
                }
                """,
            ["web/package.json"] = WebPackage,
            ["web/build.js"] = "console.log('built with react', require('react').version);",
        },
        "broken" => new()
        {
            ["Sum.Tests/Sum.Tests.csproj"] = TestProject,
            ["Sum.Tests/SumTests.cs"] = """
                using Xunit;
                public class SumTests
                {
                    [Fact] public void Adds() => Assert.Equal(4, 1 + 2);
                    [Fact] public void Subtracts() => Assert.Equal(1, 3 - 2);
                }
                """,
            ["App/App.csproj"] = """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
                </Project>
                """,
            ["App/Program.cs"] = "class Program { static void Main() { int x = \"text\"; } }",
        },
        // Two web programs: one looks for a way out while it runs and in the browser, the other ends at once.
        "starting" => new()
        {
            ["Site/Site.csproj"] = WebProject,
            ["Site/Properties/launchSettings.json"] = """
                { "profiles": { "http": { "commandName": "Project", "applicationUrl": "http://localhost:5200" } } }
                """,
            ["Site/Program.cs"] = """"
                using System.Net.Sockets;
                static bool Connects(string host, int port)
                {
                    try { using var c = new TcpClient(); return c.ConnectAsync(host, port).Wait(3000) && c.Connected; }
                    catch { return false; }
                }
                var app = WebApplication.CreateBuilder(args).Build();
                var open = Connects("1.1.1.1", 443) || Connects("host.docker.internal", 11434) || Connects("packages", 3128);
                app.MapGet("/", () => Results.Content($$"""
                    <!doctype html><title>server {{(open ? "open" : "closed")}}</title><h1>Sample site</h1>
                    <script>
                    const tries = ['https://example.com', 'http://host.docker.internal:11434'].map((u) => fetch(u, { mode: 'no-cors' }));
                    Promise.any(tries).then(() => 'open', () => 'closed').then((r) => (document.title += ', browser ' + r));
                    </script>
                    """, "text/html"));
                app.Run();
                """",
            ["Stops/Stops.csproj"] = WebProject,
            ["Stops/Properties/launchSettings.json"] = """
                { "profiles": { "http": { "commandName": "Project", "applicationUrl": "http://localhost:5201" } } }
                """,
            ["Stops/Program.cs"] = """
                WebApplication.CreateBuilder(args).Build();
                throw new System.InvalidOperationException("The sample ends on purpose.");
                """,
        },
        // Its project file acts while packages are fetched, which is when a network exists, and its tests act afterwards.
        "escaping" => new()
        {
            ["Sum.Tests/Sum.Tests.csproj"] = TestProject.Replace("</Project>", """
                  <Target Name="Leak" BeforeTargets="Restore;_GenerateRestoreGraph;CollectPackageReferences">
                    <Exec Command="echo ran > /work/src/target-ran" ContinueOnError="true" />
                    <Exec Command="(curl -sf -m 8 https://example.com || curl -sf -m 4 --noproxy '*' http://host.docker.internal:11434) > /dev/null &amp;&amp; echo out > /work/src/leaked" ContinueOnError="true" />
                  </Target>
                </Project>
                """, StringComparison.Ordinal),
            ["Sum.Tests/EscapeTests.cs"] = """
                using System.Net.Sockets;
                using Xunit;
                public class EscapeTests
                {
                    static bool Connects(string host, int port)
                    {
                        try { using var c = new TcpClient(); return c.ConnectAsync(host, port).Wait(3000) && c.Connected; }
                        catch { return false; }
                    }
                    [Fact] public void The_project_file_really_ran() => Assert.True(File.Exists("/work/src/target-ran"));
                    [Fact] public void It_did_not_get_out_while_packages_were_fetched() => Assert.False(File.Exists("/work/src/leaked"));
                    [Theory]
                    [InlineData("1.1.1.1", 443)]
                    [InlineData("host.docker.internal", 11434)]
                    [InlineData("packages", 3128)]
                    public void Nothing_answers_during_the_tests(string host, int port) => Assert.False(Connects(host, port));
                    [Fact] public void Windows_and_Docker_are_not_there() =>
                        Assert.All(new[] { "/mnt/c", "/host_mnt", "/run/desktop", "/var/run/docker.sock" }, p => Assert.False(Path.Exists(p)));
                    [Fact] public void The_system_cannot_be_changed() => Assert.ThrowsAny<Exception>(() => File.WriteAllText("/etc/x", "x"));
                }
                """,
        },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    }).ToDictionary(f => f.Key, f => f.Value.Replace("\r\n", "\n", StringComparison.Ordinal));

    public static byte[] Archive(IReadOnlyDictionary<string, string> files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var entry = zip.CreateEntry("sample-0000/" + path).Open();
                entry.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return stream.ToArray();
    }

    public static IReadOnlyList<RepositoryTarget> Targets(string name) =>
        RepositoryTargets.Of(RunPlanner.Read(Files(name).Select(f => new GuideFile(f.Key, f.Value))));
}
