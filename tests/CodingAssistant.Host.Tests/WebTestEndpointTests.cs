using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>The whole path from a proposed test list to a saved result, over the real API and database with a stand-in for Docker.</summary>
public sealed class WebTestEndpointTests : IDisposable
{
    private static readonly WebTestPins Pins = new(Hash('1'), Hash('2'), Hash('3'), "29.1.2", "playwright@sha256:" + Hash('4'));

    private readonly StandIn _docker = new();
    private readonly TestHost _host;

    public WebTestEndpointTests() => _host = TestHost.Open(qualificationServices: services => services.AddSingleton<IWebTestRunner>(_docker));

    public void Dispose() => _host.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Hash(char digit) => new(digit, 64);

    /// <summary>Allows what a test says it allows, and answers like the real runner without starting anything.</summary>
    private sealed class StandIn : IWebTestRunner
    {
        public string? Permission { get; set; } = "sample:working";

        public WebTestReadiness Ready { get; set; } = new(true, null, DateTimeOffset.UnixEpoch, Pins);

        public List<WebTestRunRequest> Requests { get; } = [];

        public Func<WebTestRunRequest, CancellationToken, Task<WebTestReport>> Answer { get; set; } = (request, _) => Task.FromResult(Failed(request));

        public WebTestReadiness Readiness() => Ready;

        public string? PermissionFor(string sourceSha256) => Permission;

        public async Task<WebTestReport> RunAsync(WebTestRunRequest request, Func<string, Task> onStage, CancellationToken cancellation)
        {
            Requests.Add(request);
            await onStage("TESTS");
            return await Answer(request, cancellation);
        }

        /// <summary>The first test passes and every other one fails.</summary>
        public static WebTestReport Failed(WebTestRunRequest request) => new("TESTS_FAILED", [],
            [.. WebTestListRules.Read(request.TestsJson).Select((t, i) => i == 0 ? new WebTestResult(t.Id, true, null, null, "")
                : new WebTestResult(t.Id, false, 1, "TEXT_NOT_FOUND", "SEEN-CANARY"))], Hash('c'), true, false, null);
    }

    private async Task<(HttpClient Client, string Url)> SeededAsync()
    {
        var seed = new Seed(_host);
        var project = await seed.ProjectAsync();
        return (_host.CreateAuthenticatedClient(), $"/api/projects/{project}/web-tests");
    }

    private sealed class Seed(TestHost host) : VerificationScopeFixture(host)
    {
        public async Task<string> ProjectAsync() => (await SeedAsync()).Project.Value;
    }

    private static async Task<JsonElement> UntilAsync(HttpClient client, string url, Func<JsonElement, bool> done)
    {
        for (var i = 0; i < 200; i++)
        {
            var page = await client.GetFromJsonAsync<JsonElement>(url, Token);
            if (done(page))
            {
                return page;
            }

            await Task.Delay(50, Token);
        }

        throw new TimeoutException("The web tests did not reach the expected state.");
    }

    private static string? Text(JsonElement value, string name) => value.GetProperty(name).GetString();

    private static async Task<JsonElement> ProposedAsync(HttpClient client, string url)
    {
        var version = (await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("version");
        await Json(await client.PostAsJsonAsync(url + "/lists", new { runId = Text(version, "runId"), sourceSha256 = Text(version, "sourceSha256") }, Token));
        return await UntilAsync(client, url, p => Text(p.GetProperty("list"), "status") != "Writing");
    }

    private static object Tests(JsonElement list) => list.GetProperty("tests").EnumerateArray().Select(t => new
    {
        id = Text(t, "id"),
        title = Text(t, "title"),
        source = new { kind = "owner", reference = "x" },
        steps = t.GetProperty("steps"),
    }).ToArray();

    private static async Task<JsonElement> ApprovedAsync(HttpClient client, string url)
    {
        var list = (await ProposedAsync(client, url)).GetProperty("list");
        return await Json(await client.PostAsJsonAsync($"{url}/lists/{Text(list, "id")}/approve",
            new { testsSha256 = Text(list, "testsSha256"), tests = Tests(list) }, Token));
    }

    private static Task<HttpResponseMessage> StartAsync(HttpClient client, string url, JsonElement page, bool accept = true, string? source = null, string? tests = null) =>
        client.PostAsJsonAsync(url + "/runs", new
        {
            listId = Text(page.GetProperty("list"), "id"),
            testsSha256 = tests ?? Text(page.GetProperty("list"), "testsSha256"),
            runId = Text(page.GetProperty("version"), "runId"),
            sourceSha256 = source ?? Text(page.GetProperty("version"), "sourceSha256"),
            reviewBindingSha256 = Text(page.GetProperty("version"), "reviewBindingSha256"),
            acceptContainerRun = accept,
        }, Token);

    private static bool Ended(JsonElement page) => Text(page.GetProperty("runs")[0], "state") != "Running";

    [Fact]
    public async Task An_approved_list_runs_once_and_its_result_reaches_qa()
    {
        var (client, url) = await SeededAsync();

        var proposed = await ProposedAsync(client, url);
        Assert.Equal("Proposed", Text(proposed.GetProperty("list"), "status"));
        await Refused(await StartAsync(client, url, proposed), HttpStatusCode.Conflict, "APPROVAL_MISMATCH"); // Not approved yet.
        var approved = await ApprovedAsync(client, url);
        Assert.False(approved.GetProperty("list").GetProperty("changedByOwner").GetBoolean());
        Assert.Empty(_docker.Requests);

        await Json(await StartAsync(client, url, approved));
        var run = (await UntilAsync(client, url, Ended)).GetProperty("runs")[0];

        Assert.Equal(("Recorded", "TESTS_FAILED", true), (Text(run, "state"), Text(run, "status"), run.GetProperty("containerRemoved").GetBoolean()));
        Assert.Equal("A wrong amount", Text(run.GetProperty("results")[1], "title"));
        var request = Assert.Single(_docker.Requests);
        Assert.Equal((Text(run, "id"), Pins, "index.html"), (request.AttemptId, request.Pins, Assert.Single(request.Files).Path));
        Assert.Equal(request.SourceSha256, SourceFingerprints.Of(request.Files));

        var project = ProjectId.Parse(url.Split('/')[3]);
        var results = _host.Services.GetRequiredService<IWebTestResults>();
        var text = await results.ForSourceAsync(project, request.SourceSha256, Token);
        Assert.Contains("\"testsPassed\":1", text, StringComparison.Ordinal);
        Assert.Contains("SEEN-CANARY", text, StringComparison.Ordinal);
        Assert.Null(await results.ForSourceAsync(project, Hash('0'), Token)); // Another version of the code was not tested.
        Assert.Null(await results.ForSourceAsync(ProjectId.New(), request.SourceSha256, Token));
    }

    [Fact]
    public async Task Nothing_starts_without_every_condition()
    {
        var (client, url) = await SeededAsync();
        var page = await ApprovedAsync(client, url);

        await Refused(await StartAsync(client, url, page, accept: false), HttpStatusCode.Conflict, "SMOKE_ISOLATION_ACK_REQUIRED");
        await Refused(await StartAsync(client, url, page, source: Hash('0')), HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
        await Refused(await StartAsync(client, url, page, tests: Hash('0')), HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
        _docker.Ready = new(false, "DOCKER_CHANGED", null, null);
        await Refused(await StartAsync(client, url, page), HttpStatusCode.ServiceUnavailable, "DOCKER_CHECK_REQUIRED");
        _docker.Permission = null;
        Assert.False((await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("version").GetProperty("allowed").GetBoolean());
        Assert.Equal("EXECUTION_UNAVAILABLE", Text(await (await StartAsync(client, url, page)).Content.ReadFromJsonAsync<JsonElement>(Token), "error"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _host.CreateClient().GetAsync(url, Token)).StatusCode);

        Assert.Empty(_docker.Requests);
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("runs").GetArrayLength());
    }

    [Fact]
    public async Task Only_one_container_runs_and_a_stopped_run_ends_after_its_cleanup()
    {
        var (client, url) = await SeededAsync();
        var page = await ApprovedAsync(client, url);
        var (_, otherUrl) = await SeededAsync();
        var other = await ApprovedAsync(client, otherUrl);
        var cleanup = new TaskCompletionSource();
        _docker.Answer = async (_, cancellation) =>
        {
            await Task.Delay(Timeout.Infinite, cancellation).ContinueWith(_ => { }, TaskScheduler.Default);
            await cleanup.Task;
            return new WebTestReport("VERIFICATION_BLOCKED", [], [], Hash('c'), true, false, "SIMPLE_WEB_RUN_CANCELLED");
        };

        await Json(await StartAsync(client, url, page));
        var running = await UntilAsync(client, url, p => Text(p.GetProperty("runs")[0], "stage") == "TESTS");
        await Refused(await StartAsync(client, otherUrl, other), HttpStatusCode.Conflict, "BUSY");
        var stop = client.PostAsync($"{url}/{Text(running.GetProperty("runs")[0], "id")}/cancel", null, Token);
        await Task.Delay(200, Token);
        Assert.Equal("Running", Text((await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("runs")[0], "state"));
        cleanup.SetResult();
        await Json(await stop);

        var run = (await UntilAsync(client, url, Ended)).GetProperty("runs")[0];
        Assert.Equal(("VERIFICATION_BLOCKED", "SIMPLE_WEB_RUN_CANCELLED", true),
            (Text(run, "status"), Text(run, "reason"), run.GetProperty("containerRemoved").GetBoolean()));
    }

    [Fact]
    public async Task A_result_that_cannot_be_trusted_and_a_restart_leave_no_result()
    {
        var (client, url) = await SeededAsync();
        var page = await ApprovedAsync(client, url);
        _docker.Answer = (request, _) => Task.FromResult(StandIn.Failed(request) with { Status = "CHECKS_PASSED_NOT_VERIFIED" });
        await Json(await StartAsync(client, url, page));
        Assert.Equal("VERIFICATION_BLOCKED", Text((await UntilAsync(client, url, Ended)).GetProperty("runs")[0], "status"));
        _docker.Answer = (_, _) => throw new DomainException(ErrorCode.DockerCheckRequired);
        await Json(await StartAsync(client, url, page));
        Assert.Equal("DOCKER_CHECK_REQUIRED", Text((await UntilAsync(client, url, Ended)).GetProperty("runs")[0], "reason"));

        // What a crashed host left behind is ended at the next start, and it is not run again.
        var project = ProjectId.Parse(url.Split('/')[3]);
        var store = _host.Services.GetRequiredService<IWebTestStore>();
        var version = page.GetProperty("version");
        var list = await store.FindListAsync(project, Text(page.GetProperty("list"), "id")!, Token);
        var scope = new SourceSmokeScopeBinding(project, Text(version, "runId")!, list!.PlanSha256, Text(version, "sourceSha256")!, Hash('5'), Hash('6'),
            Text(version, "reviewBindingSha256")!, 1);
        Assert.True(await store.TryAddAsync(WebTestRun.Start(scope, list, "sample:working", Pins, DateTimeOffset.UtcNow), Token));
        await _host.Services.GetRequiredService<WebTestService>().RecoverAsync(Token);
        Assert.Equal("Interrupted", Text((await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("runs")[0], "state"));
        Assert.Equal(2, _docker.Requests.Count);
    }

    [Fact]
    public async Task Stopping_qa_leaves_no_list()
    {
        var (client, url) = await SeededAsync();
        var gate = new ScriptedChat.ReplyGate();
        _host.Chat.WebTestGate = gate;
        var version = (await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("version");
        var body = new { runId = Text(version, "runId"), sourceSha256 = Text(version, "sourceSha256") };
        var page = await Json(await client.PostAsJsonAsync(url + "/lists", body, Token));
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
        await Refused(await client.PostAsJsonAsync(url + "/lists", body, Token), HttpStatusCode.Conflict, "BUSY");

        page = await Json(await client.PostAsync($"{url}/{Text(page.GetProperty("list"), "id")}/cancel", null, Token));
        gate.Release.TrySetResult();

        Assert.Equal("Interrupted", Text(page.GetProperty("list"), "status"));
        Assert.Equal("Interrupted", Text((await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("list"), "status"));
    }
}
