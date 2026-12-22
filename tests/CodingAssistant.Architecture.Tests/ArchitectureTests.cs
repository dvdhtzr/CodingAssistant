using System.Net;
using System.Net.Http.Headers;
using System.Xml.Linq;
using CodingAssistant.Host.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Architecture.Tests;

/// <summary>Enforces ADR V2-001 §4 and §7 so the structure cannot silently erode.</summary>
public sealed class DependencyRuleTests
{
    // Allowed project references per production project. Anything else fails.
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["CodingAssistant.Domain"] = [],
        ["CodingAssistant.Application"] = ["CodingAssistant.Domain"],
        ["CodingAssistant.Agents"] = ["CodingAssistant.Application"],
        ["CodingAssistant.CodeAtlas"] = ["CodingAssistant.Application"],
        ["CodingAssistant.Infrastructure"] = ["CodingAssistant.Application"],
        // The closed execution pilot. Only the Host may use it, and only through NativePilotServices.
        ["CodingAssistant.NativePilot"] = ["CodingAssistant.Infrastructure"],
        // Not part of the application, so no other project may list it here.
        ["CodingAssistant.Investigation"] = ["CodingAssistant.CodeAtlas"],
        ["CodingAssistant.Host"] =
        [
            "CodingAssistant.Application", "CodingAssistant.Agents",
            "CodingAssistant.CodeAtlas", "CodingAssistant.Infrastructure",
            "CodingAssistant.NativePilot",
        ],
    };

    public static TheoryData<string> Projects => [.. Allowed.Keys];

    [Theory]
    [MemberData(nameof(Projects))]
    public void Project_references_follow_the_dependency_rule(string project)
    {
        var references = Repository.ProjectFile(project)
            .Descendants("ProjectReference")
            .Select(r => Path.GetFileNameWithoutExtension(r.Attribute("Include")!.Value))
            .ToArray();

        Assert.All(references, reference => Assert.Contains(reference, Allowed[project]));
    }

    [Fact]
    public void Every_production_project_is_covered_by_the_rule()
    {
        var projects = Directory.GetDirectories(Path.Combine(Repository.Root, "src"))
            .Select(Path.GetFileName)
            .Where(name => File.Exists(Path.Combine(Repository.Root, "src", name!, name + ".csproj")));

        Assert.All(projects, project => Assert.True(Allowed.ContainsKey(project!), $"{project} has no dependency rule"));
    }

    [Fact]
    public void Domain_has_no_package_references()
    {
        Assert.Empty(Repository.ProjectFile("CodingAssistant.Domain").Descendants("PackageReference"));
    }
}

public sealed class CodeBudgetTests
{
    private const int MaxLines = 400;

    // Listed exceptions (ADR V2-001 §7). Each needs a reason and a ceiling, so it cannot grow unnoticed.
    private static readonly Dictionary<string, int> Exceptions = new(StringComparer.Ordinal)
    {
        // One 528-line method ported verbatim from v1; refactor only once the ported smoke checks guard it.
        ["src/CodingAssistant.CodeAtlas/CodeAtlasEcmaIndexer.cs"] = 545,
    };

    [Fact]
    public void Source_files_stay_within_the_line_budget()
    {
        var oversized = Directory
            .EnumerateFiles(Path.Combine(Repository.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}"))
            .Select(file => (File: Path.GetRelativePath(Repository.Root, file), Lines: File.ReadLines(file).Count()))
            .Where(entry => entry.Lines > Exceptions.GetValueOrDefault(entry.File.Replace('\\', '/'), MaxLines))
            .Select(entry => $"{entry.File}: {entry.Lines} lines");

        Assert.Empty(oversized);
    }
}

public sealed class EndpointAuthenticationTests : IClassFixture<EndpointAuthenticationTests.Host>
{
    private readonly Host _host;

    public EndpointAuthenticationTests(Host host) => _host = host;

    public sealed class Host : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("CodingAssistant:OwnerToken", new string('a', 64));
            builder.UseSetting("CodingAssistant:KnowledgeEnabled", "true");
            builder.UseSetting("CodingAssistant:McpFixtureEnabled", "true");
            builder.UseSetting("CodingAssistant:McpFixturePort", "5197");
            builder.UseSetting("CodingAssistant:DataDirectory",
                Path.Combine(Path.GetTempPath(), "ca-v2-arch-" + Guid.NewGuid().ToString("N")));
        }
    }

    [Fact]
    public async Task Every_api_route_except_the_bootstrap_requires_a_bearer()
    {
        var endpoints = _host.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api", StringComparison.Ordinal) == true)
            .ToList();
        Assert.NotEmpty(endpoints);

        var client = _host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new string('b', 64));
        foreach (var endpoint in endpoints)
        {
            var path = Concrete(endpoint.RoutePattern.RawText!);
            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"];
            foreach (var method in methods)
            {
                if (method == "POST" && path == SecurityMiddleware.BootstrapPath)
                {
                    continue;
                }

                using var request = new HttpRequestMessage(new HttpMethod(method), path);
                var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
                Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {path} did not require authentication");
            }
        }
    }

    // Replaces each route parameter ("{id}", "{sequence:int}") with a value that matches common constraints.
    private static string Concrete(string pattern) =>
        System.Text.RegularExpressions.Regex.Replace(pattern, "\\{[^}]+\\}", "1");
}

internal static class Repository
{
    public static string Root { get; } = FindRoot();

    public static XDocument ProjectFile(string project) =>
        XDocument.Load(Path.Combine(Root, "src", project, project + ".csproj"));

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CodingAssistant.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("v2 solution root not found");
    }
}
