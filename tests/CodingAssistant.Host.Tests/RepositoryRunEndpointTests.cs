using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>From an opened project to a saved result, over the real API and database with a stand-in for Docker.</summary>
public sealed class RepositoryRunEndpointTests : IDisposable
{
    private static readonly byte[] Project = FixtureArchiveDownloader.Build(
        ("r/App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"),
        ("r/App/Program.cs", "var app = 1;"),
        ("r/App/logo.png", "a file the import does not keep"));

    private readonly StandIn _docker = new();
    private readonly TestHost _host;

    public RepositoryRunEndpointTests()
    {
        _host = TestHost.Open(qualificationServices: services => services.AddSingleton<IRepositoryRunner>(_docker));
        _host.Archives.Served = Project;
    }

    public void Dispose() => _host.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class StandIn : IRepositoryRunner
    {
        public AllowedRepository? Permission { get; set; }

        public string? Missing { get; set; }

        public bool Removes { get; set; } = true;

        public List<RepositoryRunRequest> Requests { get; } = [];

        public List<string> CleanedUp { get; } = [];

        public Func<RepositoryRunRequest, CancellationToken, Task<RepositoryRunReport>> Answer { get; set; } =
            (request, _) => Task.FromResult(new RepositoryRunReport(
            [
                new(RepositoryStepKind.Safety, "", RepositoryStepStatus.Passed, 1, "blocked", null, []),
                .. request.Targets.SelectMany(t => new RepositoryStep[]
                {
                    new(RepositoryStepKind.Download, t.Name, RepositoryStepStatus.Passed, 2, "", null, []),
                    new(RepositoryStepKind.Build, t.Name, RepositoryStepStatus.Failed, 3, "error CS0029", null, []),
                }),
            ], true, null));

        public string? NotReady() => Missing;

        public string? PermissionFor(string sourceSha256) => Permission?.SourceSha256 == sourceSha256 ? Permission.Permission : null;

        public AllowedRepository? Allowed(string owner, string repo, string commit) => Permission;

        public async Task<RepositoryRunReport> RunAsync(RepositoryRunRequest request, Func<RepositoryStepKind, string, Task> onStep, CancellationToken cancellation)
        {
            Requests.Add(request);
            await onStep(RepositoryStepKind.Build, "App");
            return await Answer(request, cancellation);
        }

        public Task<bool> CleanUpAsync(string attemptId, CancellationToken cancellation)
        {
            CleanedUp.Add(attemptId);
            return Task.FromResult(Removes);
        }
    }

    private async Task<(HttpClient Client, string Url, JsonElement Page)> OpenedAsync(bool allowed = true)
    {
        if (allowed)
        {
            _docker.Permission = new(_host.Services.GetRequiredService<IRepositoryArchiveReader>().Fingerprint(Project), "repository:example/Project");
        }

        var client = _host.CreateAuthenticatedClient();
        var opened = await Json(await client.PostAsJsonAsync("/api/projects/open-github",
            new { requestId = HexId.New(), repositoryUrl = "https://github.com/example/Project", commitSha = new string('a', 40) }, Token));
        var url = $"/api/projects/{opened.GetProperty("projectId").GetString()}/atlas-imports/{opened.GetProperty("import").GetProperty("id").GetString()}/runs";
        return (client, url, await client.GetFromJsonAsync<JsonElement>(url, Token));
    }

    private static Task<HttpResponseMessage> StartAsync(HttpClient client, string url, JsonElement page, bool accept = true, string? source = null, string? revision = null) =>
        client.PostAsJsonAsync(url, new
        {
            sourceRevision = revision ?? Text(page, "sourceRevision"),
            sourceSha256 = source ?? Text(page, "sourceSha256") ?? new string('0', 64),
            acceptContainerRun = accept,
        }, Token);

    private static string? Text(JsonElement value, string name) => value.GetProperty(name).GetString();

    private static async Task<JsonElement> UntilAsync(HttpClient client, string url, Func<JsonElement, bool> done)
    {
        for (var i = 0; i < 200; i++)
        {
            var run = (await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("runs")[0];
            if (done(run))
            {
                return run;
            }

            await Task.Delay(50, Token);
        }

        throw new TimeoutException("The run did not reach the expected state.");
    }

    [Fact]
    public async Task An_approved_run_gets_every_file_of_the_commit_and_its_result_is_saved()
    {
        var (client, url, page) = await OpenedAsync();
        Assert.Equal("App", Text(Assert.Single(page.GetProperty("parts").EnumerateArray()), "name"));

        await Json(await StartAsync(client, url, page));
        var run = await UntilAsync(client, url, r => Text(r, "state") != "Running");

        Assert.Equal(("Recorded", "Failed", true), (Text(run, "state"), Text(run, "outcome"), run.GetProperty("containersRemoved").GetBoolean()));
        Assert.Equal("error CS0029", Text(run.GetProperty("steps")[2], "output"));
        var request = Assert.Single(_docker.Requests);
        Assert.Equal((Project, Text(run, "id")), (request.Archive, request.AttemptId));
    }

    [Fact]
    public async Task The_picture_of_a_started_part_comes_with_the_newest_result_only()
    {
        _docker.Answer = (request, _) => Task.FromResult(new RepositoryRunReport(
            [new(RepositoryStepKind.Start, "App", RepositoryStepStatus.Passed, 1, "", null, [], new(200, "Shop", [0xFF, 0xD8, 0xFF]))], true, null));
        var (client, url, page) = await OpenedAsync();
        for (var i = 0; i < 2; i++)
        {
            await Json(await StartAsync(client, url, page));
            await UntilAsync(client, url, r => Text(r, "state") != "Running");
        }

        var seen = (await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("runs").EnumerateArray()
            .Select(r => r.GetProperty("steps")[0].GetProperty("page")).ToArray();
        Assert.Equal(["/9j/", null], seen.Select(p => Text(p, "jpeg")));
        Assert.All(seen, p => Assert.Equal((200, "Shop"), (p.GetProperty("status").GetInt32(), Text(p, "title"))));
    }

    [Fact]
    public async Task The_guide_says_what_really_happened_but_not_when_the_app_was_the_reason()
    {
        RepositoryRunReport Report(string? reason) => new(
        [
            new(RepositoryStepKind.Safety, "", RepositoryStepStatus.Passed, 1, "", null, []),
            new(RepositoryStepKind.Download, "App", RepositoryStepStatus.Passed, 1, "", null, []),
            new(RepositoryStepKind.Build, "App", RepositoryStepStatus.Failed, 1, "", new(3, 1, 0), [], new(200, "<b>[x](http://y)", null)),
        ], true, reason);
        _docker.Answer = (_, _) => Task.FromResult(Report("DOCKER_FAILED"));
        var (client, url, page) = await OpenedAsync();
        var parts = url.Split('/');
        var results = _host.Services.GetRequiredService<Application.Atlas.IGuideRunResults>();
        await Json(await StartAsync(client, url, page));
        await UntilAsync(client, url, r => Text(r, "state") != "Running");
        Assert.Null(await results.NewestAsync(ProjectId.Parse(parts[3]), parts[5], Token));

        _docker.Answer = (_, _) => Task.FromResult(Report(null));
        await Json(await StartAsync(client, url, page));
        await UntilAsync(client, url, r => Text(r, "state") != "Running");
        var result = await results.NewestAsync(ProjectId.Parse(parts[3]), parts[5], Token);

        Assert.False(result!.Passed);
        Assert.Equal(["App: package download worked",
            "App: build failed, 3 passed, 1 failed, 0 skipped, its first page answered with 200 and is called \u201C<b>[x](http://y)\u201D"], result.Lines);
    }

    [Fact]
    public async Task A_run_needs_the_permission_the_exact_version_and_the_owners_yes()
    {
        var (client, url, page) = await OpenedAsync(allowed: false);
        Assert.Null(Text(page, "sourceSha256"));
        await Refused(await StartAsync(client, url, page), HttpStatusCode.ServiceUnavailable, "EXECUTION_UNAVAILABLE");

        (client, url, page) = await OpenedAsync();
        await Refused(await StartAsync(client, url, page, accept: false), HttpStatusCode.Conflict, "SMOKE_ISOLATION_ACK_REQUIRED");
        await Refused(await StartAsync(client, url, page, source: new string('0', 64)), HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
        await Refused(await StartAsync(client, url, page, revision: new string('0', 64)), HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
        _docker.Missing = "DOCKER_CHECK_REQUIRED";
        await Refused(await StartAsync(client, url, page), HttpStatusCode.ServiceUnavailable, "DOCKER_CHECK_REQUIRED");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _host.CreateClient().GetAsync(url, Token)).StatusCode);
        Assert.Empty(_docker.Requests);
    }

    [Fact]
    public async Task Other_files_under_the_same_commit_never_reach_a_container()
    {
        var (client, url, page) = await OpenedAsync();
        _host.Archives.Served = FixtureArchiveDownloader.Build(("r/App/App.csproj", "changed"));

        await Json(await StartAsync(client, url, page));
        var run = await UntilAsync(client, url, r => Text(r, "state") != "Running");

        Assert.Equal(("Blocked", "SOURCE_SCOPE_CHANGED"), (Text(run, "outcome"), Text(run, "reason")));
        Assert.Empty(_docker.Requests);
    }

    [Fact]
    public async Task One_run_at_a_time_and_stopping_it_waits_for_its_containers()
    {
        _docker.Answer = async (_, cancellation) =>
        {
            await Task.Delay(Timeout.Infinite, cancellation);
            throw new InvalidOperationException();
        };
        var (client, url, page) = await OpenedAsync();
        var (_, otherUrl, otherPage) = await OpenedAsync();
        await Json(await StartAsync(client, url, page));
        var running = await UntilAsync(client, url, r => Text(r, "step") == "Build");

        await Refused(await StartAsync(client, otherUrl, otherPage), HttpStatusCode.Conflict, "BUSY");
        var id = Text(running, "id")!;
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"{otherUrl}/{id}/cancel", null, Token)).StatusCode);
        var run = (await Json(await client.PostAsync($"{url}/{id}/cancel", null, Token))).GetProperty("runs")[0];

        Assert.Equal(("Interrupted", null, true), (Text(run, "state"), Text(run, "outcome"), run.GetProperty("containersRemoved").GetBoolean()));
        Assert.Equal([id], _docker.CleanedUp);
    }

    [Fact]
    public async Task What_a_run_left_behind_is_removed_before_the_next_one_starts()
    {
        var works = _docker.Answer;
        _docker.Answer = (_, _) => throw new InvalidOperationException("The app lost Docker.");
        _docker.Removes = false;
        var (client, url, page) = await OpenedAsync();
        await Json(await StartAsync(client, url, page));
        var lost = await UntilAsync(client, url, r => Text(r, "state") != "Running");
        Assert.Equal(("Blocked", false), (Text(lost, "outcome"), lost.GetProperty("containersRemoved").GetBoolean()));

        await Json(await StartAsync(client, url, page));
        var blocked = await UntilAsync(client, url, r => Text(r, "state") != "Running");
        Assert.Equal("DOCKER_CHECK_REQUIRED", Text(blocked, "reason"));
        Assert.Single(_docker.Requests);

        (_docker.Removes, _docker.Answer) = (true, works);
        await Json(await StartAsync(client, url, page));
        Assert.Equal("Failed", Text(await UntilAsync(client, url, r => Text(r, "state") != "Running"), "outcome"));
        Assert.All((await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("runs").EnumerateArray(),
            r => Assert.True(r.GetProperty("containersRemoved").GetBoolean()));
    }
}
