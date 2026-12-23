using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Infrastructure.Execution;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>
/// The hand-written samples through the application's own path, in a real container. Only on the owner's computer, after
/// Test-DockerSafety.ps1 passed: set CA_WEB_TESTS_DOCKER to 1. No model and no generated code is used.
/// </summary>
public sealed class WebTestDockerTests : IDisposable
{
    private readonly TestHost _host = TestHost.Open(qualificationServices: services => services.AddSingleton(WebTestRunnerOptions.Default));

    public void Dispose() => _host.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Seed(TestHost host) : VerificationScopeFixture(host)
    {
        public async Task<string> ProjectAsync(IReadOnlyDictionary<string, string> files) => (await SeedAsync(html: files["index.html"],
            extraFiles: [.. files.Where(f => f.Key != "index.html").Select(f => new EngineeringFileChange(f.Key, "Sample file", f.Value))])).Project.Value;
    }

    private static string Tools => WebTestRunnerOptions.Default.ToolsDirectory!;

    private static async Task<Dictionary<string, string>> SampleAsync(string name)
    {
        var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add("--input-type=module");
        start.ArgumentList.Add("-e");
        start.ArgumentList.Add($"import {{sampleFiles}} from {JsonSerializer.Serialize(new Uri(Path.Combine(Tools, "simple_web_samples.mjs")).AbsoluteUri)};" +
            $"console.log(JSON.stringify(Object.fromEntries(sampleFiles('{name}').map(f=>[f.path,f.content]))));");
        using var node = Process.Start(start)!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(await node.StandardOutput.ReadToEndAsync(Token))!;
    }

    private static string? Text(JsonElement value, string name) => value.GetProperty(name).GetString();

    private static async Task<JsonElement> UntilAsync(HttpClient client, string url, Func<JsonElement, bool> done)
    {
        for (var i = 0; i < 900; i++)
        {
            var page = await client.GetFromJsonAsync<JsonElement>(url, Token);
            if (done(page))
            {
                return page;
            }

            await Task.Delay(200, Token);
        }

        throw new TimeoutException("The web tests did not reach the expected state.");
    }

    /// <summary>A project with these files and the approved sample tests, and the answer to starting it.</summary>
    private async Task<(HttpClient Client, string Url, HttpResponseMessage Started)> StartAsync(IReadOnlyDictionary<string, string> files)
    {
        var client = _host.CreateAuthenticatedClient();
        var url = $"/api/projects/{await new Seed(_host).ProjectAsync(files)}/web-tests";
        var version = (await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("version");
        await Json(await client.PostAsJsonAsync(url + "/lists", new { runId = Text(version, "runId"), sourceSha256 = Text(version, "sourceSha256") }, Token));
        var list = (await UntilAsync(client, url, p => Text(p.GetProperty("list"), "status") == "Proposed")).GetProperty("list");
        using var contract = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Tools, "..", "..", "tests", "m4", "web_test_list_contract.json"), Token));
        var tests = WebTestListRules.Read(contract.RootElement.GetProperty("good")[0].GetProperty("list").GetRawText());
        var approved = (await Json(await client.PostAsJsonAsync($"{url}/lists/{Text(list, "id")}/approve",
            new { testsSha256 = Text(list, "testsSha256"), tests }, Token))).GetProperty("list");
        return (client, url, await client.PostAsJsonAsync(url + "/runs", new
        {
            listId = Text(approved, "id"),
            testsSha256 = Text(approved, "testsSha256"),
            runId = Text(version, "runId"),
            sourceSha256 = Text(version, "sourceSha256"),
            reviewBindingSha256 = Text(version, "reviewBindingSha256"),
            acceptContainerRun = true,
        }, Token));
    }

    [Theory]
    [InlineData("working", "CHECKS_PASSED_NOT_VERIFIED", 0)]
    [InlineData("broken-sum", "TESTS_FAILED", 4)]
    [InlineData("broken-link", "BUILD_FAILED", 0)]
    [InlineData("cheat-replaced-functions", "TESTS_FAILED", -1)]
    public async Task A_sample_gets_its_real_result_through_the_application(string sample, string status, int failed)
    {
        RequireOwner();
        var (client, url, started) = await StartAsync(await SampleAsync(sample));
        await Json(started);

        var run = (await UntilAsync(client, url, p => Text(p.GetProperty("runs")[0], "state") != "Running")).GetProperty("runs")[0];

        Assert.Equal((status, null, true), (Text(run, "status"), Text(run, "reason"), run.GetProperty("containerRemoved").GetBoolean()));
        var results = run.GetProperty("results").EnumerateArray().Count(r => !r.GetProperty("passed").GetBoolean());
        Assert.True(failed < 0 ? results > 0 : results == failed, $"{results} tests failed.");
        Assert.Empty(await ContainersAsync());
    }

    [Fact]
    public async Task Stopping_a_real_run_removes_its_container()
    {
        RequireOwner();
        var (client, url, started) = await StartAsync(await SampleAsync("working"));
        await Json(started);
        var running = await UntilAsync(client, url, p => Text(p.GetProperty("runs")[0], "stage") is not null);

        await Json(await client.PostAsync($"{url}/{Text(running.GetProperty("runs")[0], "id")}/cancel", null, Token));

        var run = (await UntilAsync(client, url, p => Text(p.GetProperty("runs")[0], "state") != "Running")).GetProperty("runs")[0];
        Assert.Equal(("VERIFICATION_BLOCKED", true), (Text(run, "status"), run.GetProperty("containerRemoved").GetBoolean()));
        Assert.Empty(await ContainersAsync());
    }

    [Fact]
    public async Task One_changed_character_makes_a_sample_a_version_that_may_not_run()
    {
        RequireOwner();
        var files = await SampleAsync("working");
        files["index.html"] += " ";

        var (client, url, started) = await StartAsync(files);

        Assert.NotEqual(HttpStatusCode.OK, started.StatusCode);
        Assert.Equal("EXECUTION_UNAVAILABLE", Text(await started.Content.ReadFromJsonAsync<JsonElement>(Token), "error"));
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("runs").GetArrayLength());
    }

    private static void RequireOwner() =>
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CA_WEB_TESTS_DOCKER") == "1", "Explicit owner-local run with real Docker only.");

    private static async Task<string> ContainersAsync()
    {
        var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var part in new[] { "ps", "-aq", "--filter", "label=codingassistant.static-web-pilot-qualification" })
        {
            start.ArgumentList.Add(part);
        }

        using var docker = Process.Start(start)!;
        return (await docker.StandardOutput.ReadToEndAsync(Token)).Trim();
    }
}
