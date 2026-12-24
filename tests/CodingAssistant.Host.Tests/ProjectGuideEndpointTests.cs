using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Domain.Primitives;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>Opening a public commit as a project, and the owner-started guide to it, over the real API and database.</summary>
public sealed class ProjectGuideEndpointTests(TestHost host) : IClassFixture<TestHost>
{
    private const string Repository = "https://github.com/example/Project";

    private static readonly string CommitA = new('a', 40);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> OpenAsync(HttpClient client, string requestId, string commit, string repository = Repository) =>
        client.PostAsJsonAsync("/api/projects/open-github", new { requestId, repositoryUrl = repository, commitSha = commit }, Token);

    /// <summary>Opens the fixture project; returns its guide URL and source revision.</summary>
    private static async Task<(string Url, string Revision)> OpenedAsync(HttpClient client)
    {
        var opened = await Json(await OpenAsync(client, HexId.New(), CommitA));
        var import = opened.GetProperty("import");
        return ($"/api/projects/{opened.GetProperty("projectId").GetString()}/atlas-imports/{import.GetProperty("id").GetString()}/guide",
            import.GetProperty("sourceRevision").GetString()!);
    }

    private static async Task<JsonElement> EndedAsync(HttpClient client, string url)
    {
        for (var i = 0; i < 200; i++)
        {
            var guide = (await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("guide");
            if (guide.GetProperty("status").GetString() != "Running")
            {
                return guide;
            }

            await Task.Delay(50, Token);
        }

        throw new TimeoutException("The guide did not end.");
    }

    [Fact]
    public async Task One_request_opens_one_project_at_the_exact_commit()
    {
        var client = host.CreateAuthenticatedClient();
        var requestId = HexId.New();
        var before = host.Archives.Downloads;

        var first = await Json(await OpenAsync(client, requestId, CommitA));
        var again = await Json(await OpenAsync(client, requestId, CommitA));
        var project = await client.GetFromJsonAsync<JsonElement>("/api/projects/" + first.GetProperty("projectId").GetString(), Token);

        Assert.Equal(first.GetProperty("projectId").GetString(), again.GetProperty("projectId").GetString());
        Assert.Equal(first.GetProperty("import").GetProperty("id").GetString(), again.GetProperty("import").GetProperty("id").GetString());
        Assert.Equal(1, host.Archives.Downloads - before);
        Assert.Equal(CommitA, first.GetProperty("import").GetProperty("commitSha").GetString());
        Assert.Equal("example/Project", project.GetProperty("title").GetString());
        Assert.Contains(CommitA, project.GetProperty("objective").GetString(), StringComparison.Ordinal);
        Assert.False((await OpenAsync(client, requestId, new string('b', 40))).IsSuccessStatusCode); // Another commit is another request.
    }

    [Fact]
    public async Task The_newest_commit_is_looked_up_without_opening_anything()
    {
        var client = host.CreateAuthenticatedClient();
        const string find = "/api/github/newest-commit?repositoryUrl=";
        var before = host.Archives.Downloads;

        var found = await client.GetFromJsonAsync<JsonElement>(find + Repository + ".git", Token);

        Assert.Equal((Repository, FixtureArchiveDownloader.Newest),
            (found.GetProperty("repositoryUrl").GetString(), found.GetProperty("commitSha").GetString()));
        Assert.Equal(before, host.Archives.Downloads);
        await Refused(await client.GetAsync(find + "https://example.com/a/b", Token), HttpStatusCode.BadRequest, "ATLAS_IMPORT_INPUT_INVALID");
        await Refused(await client.GetAsync("/api/github/newest-commit", Token), HttpStatusCode.BadRequest, "ATLAS_IMPORT_INPUT_INVALID");
        Assert.False((await client.GetAsync(find + "https://github.com/example/Missing", Token)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateClient().GetAsync(find + Repository, Token)).StatusCode);
    }

    [Fact]
    public async Task A_commit_that_cannot_be_opened_leaves_no_project()
    {
        var client = host.CreateAuthenticatedClient();
        var missing = new string('f', 40);
        host.Archives.Missing.TryAdd(missing, 0);
        var before = (await client.GetFromJsonAsync<JsonElement>("/api/projects?limit=100", Token)).GetArrayLength();

        Assert.False((await OpenAsync(client, HexId.New(), missing)).IsSuccessStatusCode);
        await Refused(await OpenAsync(client, HexId.New(), "main"), HttpStatusCode.BadRequest, "ATLAS_IMPORT_INPUT_INVALID");
        await Refused(await OpenAsync(client, HexId.New(), CommitA, "https://example.com/a/b"), HttpStatusCode.BadRequest, "ATLAS_IMPORT_INPUT_INVALID");

        Assert.Equal(before, (await client.GetFromJsonAsync<JsonElement>("/api/projects?limit=100", Token)).GetArrayLength());
        Assert.Equal(HttpStatusCode.Unauthorized, (await OpenAsync(host.CreateClient(), HexId.New(), CommitA)).StatusCode);
    }

    [Fact]
    public async Task The_owner_gets_facts_then_a_checked_guide_and_its_markdown()
    {
        var client = host.CreateAuthenticatedClient();
        var (url, revision) = await OpenedAsync(client);

        var page = await client.GetFromJsonAsync<JsonElement>(url, Token);
        await Refused(await client.PostAsJsonAsync(url, new { sourceRevision = new string('0', 64) }, Token), HttpStatusCode.Conflict, "STALE_REVISION");
        await Json(await client.PostAsJsonAsync(url, new { sourceRevision = revision }, Token));
        var guide = await EndedAsync(client, url);
        var markdown = await client.GetAsync($"{url}/{guide.GetProperty("id").GetString()}/markdown", Token);
        var other = $"/api/projects/{(await host.SeedProjectAsync()).Id}" + url[url.IndexOf("/atlas-imports", StringComparison.Ordinal)..];

        Assert.Equal(JsonValueKind.Null, page.GetProperty("guide").ValueKind); // Opening a project starts no model.
        Assert.Contains(page.GetProperty("facts").GetProperty("languages").EnumerateArray(), l => l.GetProperty("name").GetString() == "C#");
        Assert.False(string.IsNullOrEmpty(page.GetProperty("run").GetProperty("outlook").GetString()));
        Assert.NotEqual(0, page.GetProperty("leftOut").GetArrayLength());
        Assert.Equal("Completed", guide.GetProperty("status").GetString());
        var sections = guide.GetProperty("sections").EnumerateArray().ToArray();
        Assert.Equal(["Purpose", "Structure", "Changes", "Questions"], sections.Select(s => s.GetProperty("kind").GetString()));
        Assert.All(sections, s => Assert.Equal("Sample/Order.cs",
            Assert.Single(s.GetProperty("statements").EnumerateArray()).GetProperty("path").GetString()));
        Assert.All(sections, s => Assert.Equal(1, s.GetProperty("leftOut").GetInt32())); // The made-up file is never shown as a fact.
        Assert.Equal("text/markdown", markdown.Content.Headers.ContentType?.MediaType);
        var text = await markdown.Content.ReadAsStringAsync(Token);
        Assert.Contains("Not built or run", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Missing.cs", text, StringComparison.Ordinal);
        await Refused(await client.GetAsync(other, Token), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task A_stopped_guide_stays_stopped_when_the_model_answers_late()
    {
        using var own = new TestHost();
        var client = own.CreateAuthenticatedClient();
        var (url, revision) = await OpenedAsync(client);
        var gate = own.Chat.GuideGate = new ScriptedChat.ReplyGate();

        var started = await Json(await client.PostAsJsonAsync(url, new { sourceRevision = revision }, Token));
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
        var repeat = await Json(await client.PostAsJsonAsync(url, new { sourceRevision = revision }, Token));
        var id = started.GetProperty("guide").GetProperty("id").GetString();
        Assert.Equal(id, repeat.GetProperty("guide").GetProperty("id").GetString()); // One click too many starts nothing.
        await Refused(await client.GetAsync($"{url}/{id}/markdown", Token), HttpStatusCode.Conflict, "INVALID_STATE");

        var stopped = await Json(await client.PostAsync($"{url}/{id}/cancel", null, Token));
        gate.Release.TrySetResult();
        own.Chat.GuideGate = null;
        await Task.Delay(300, Token);
        var after = await client.GetFromJsonAsync<JsonElement>(url, Token);

        Assert.Equal("Interrupted", stopped.GetProperty("guide").GetProperty("status").GetString());
        Assert.Equal("Interrupted", after.GetProperty("guide").GetProperty("status").GetString());
        Assert.Equal(0, after.GetProperty("guide").GetProperty("sections").GetArrayLength());
    }

    [Fact]
    public async Task A_restart_ends_a_running_guide_and_the_owner_can_start_a_new_one()
    {
        string directory, url, revision;
        using (var first = TestHost.Open(retainDataDirectory: true))
        {
            directory = first.DataDirectory;
            var client = first.CreateAuthenticatedClient();
            (url, revision) = await OpenedAsync(client);
            var gate = first.Chat.GuideGate = new ScriptedChat.ReplyGate();
            await Json(await client.PostAsJsonAsync(url, new { sourceRevision = revision }, Token));
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
            _ = Task.Run(async () => { await Task.Delay(200, CancellationToken.None); gate.Release.TrySetResult(); }, CancellationToken.None);
        }

        using var second = TestHost.Open(directory);
        var reopened = second.CreateAuthenticatedClient();
        Assert.Equal("Interrupted", (await EndedAsync(reopened, url)).GetProperty("status").GetString());
        await Json(await reopened.PostAsJsonAsync(url, new { sourceRevision = revision }, Token));
        Assert.Equal("Completed", (await EndedAsync(reopened, url)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Unusable_answers_end_the_guide_with_a_reason()
    {
        using var own = new TestHost();
        own.Chat.GuideReply = "I will not answer in JSON.";
        var client = own.CreateAuthenticatedClient();
        var (url, revision) = await OpenedAsync(client);

        await Json(await client.PostAsJsonAsync(url, new { sourceRevision = revision }, Token));
        var guide = await EndedAsync(client, url);

        Assert.Equal(("Failed", "MODEL_OUTPUT_REJECTED"), (guide.GetProperty("status").GetString(), guide.GetProperty("errorCode").GetString()));
        Assert.All(guide.GetProperty("sections").EnumerateArray(), s => Assert.False(s.GetProperty("answered").GetBoolean()));
    }
}
