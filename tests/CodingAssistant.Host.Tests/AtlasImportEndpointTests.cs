using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>
/// v1 Code Atlas smoke checks for repository imports (store and HTTP acceptance sections), ported onto the v2 API
/// with the same fixture archive. Each assertion message names the v1 check it carries.
/// </summary>
public sealed class AtlasImportEndpointTests(TestHost host) : IClassFixture<TestHost>
{
    private static readonly string CommitA = new('a', 40);
    private static readonly string CommitB = new('b', 40);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> ImportAsync(HttpClient client, string projectUrl, string repository, string commit) =>
        client.PostAsJsonAsync(projectUrl + "/atlas-imports", new { repositoryUrl = repository, commitSha = commit }, Token);

    [Fact]
    public async Task Imports_are_pinned_idempotent_scoped_and_compared_without_new_downloads()
    {
        var client = host.CreateAuthenticatedClient();
        var a = $"/api/projects/{(await host.SeedProjectAsync("Repository A")).Id}";
        var b = $"/api/projects/{(await host.SeedProjectAsync("Repository B")).Id}";
        var before = host.Archives.Downloads;

        var first = await Json(await ImportAsync(client, a, "https://github.com/example/Project", CommitA));
        var downloadedFor = host.Archives.Last;
        var repeat = await Json(await ImportAsync(client, a, "https://github.com/example/Project.git", CommitA));
        var id = first.GetProperty("id").GetString();
        var graph = await client.GetFromJsonAsync<JsonElement>($"{a}/atlas-imports/{id}", Token);
        var file = await client.GetFromJsonAsync<JsonElement>($"{a}/atlas-imports/{id}/file?path=Sample%2FOrder.cs", Token);
        var second = await Json(await ImportAsync(client, a, "https://github.com/example/Project", CommitB));
        var drift = await client.GetFromJsonAsync<JsonElement>(
            $"{a}/atlas-imports/drift?from={id}&to={second.GetProperty("id").GetString()}", Token);
        var listA = await client.GetFromJsonAsync<JsonElement>(a + "/atlas-imports", Token);
        var listB = await client.GetFromJsonAsync<JsonElement>(b + "/atlas-imports", Token);

        Assert.True(first.GetProperty("indexedFiles").GetInt32() == 3 && first.GetProperty("commitSha").GetString() == CommitA,
            "import is pinned to exact owner, project, commit and file count");
        Assert.True(downloadedFor == new Domain.Atlas.GitHubCommit("example", "Project", CommitA),
            "only whitelisted repository segments reach the network boundary");
        Assert.True(repeat.GetProperty("id").GetString() == id, "duplicate pinned import is idempotent");
        Assert.True(graph.GetProperty("graph").GetProperty("nodes").EnumerateArray()
            .Any(n => n.GetProperty("kind").GetString() == "Class" && n.GetProperty("name").GetString() == "Order"),
            "HTTP graph endpoint returns actual imported C# symbols");
        Assert.True(file.GetProperty("content").GetString()!.Contains("void Place()", StringComparison.Ordinal) &&
            file.GetProperty("sha256").GetString()!.Length == 64, "imported file source is available via authenticated project scope");
        Assert.True(second.GetProperty("id").GetString() != id, "saved commit snapshots retain independent identities");
        Assert.True(drift.GetProperty("addedEntities").GetInt32() == 0 && drift.GetProperty("removedEntities").GetInt32() == 0 &&
            drift.GetProperty("addedRelationships").GetInt32() == 0, "same archived code produces no phantom import architecture changes");
        Assert.True(host.Archives.Downloads - before == 2, "comparing saved commits never downloads a third archive");
        Assert.True(listA.GetArrayLength() == 2 && listB.GetArrayLength() == 0, "import directory is project-scoped");

        await Refused(await client.GetAsync($"{b}/atlas-imports/{id}", Token), HttpStatusCode.NotFound, "NOT_FOUND");
        await Refused(await client.GetAsync($"{b}/atlas-imports/{id}/file?path=Sample%2FOrder.cs", Token), HttpStatusCode.NotFound, "NOT_FOUND");
        await Refused(await client.GetAsync($"{a}/atlas-imports/{id}/file?path=..%2Fprivate.cs", Token), HttpStatusCode.NotFound, "NOT_FOUND");
        await Refused(await client.GetAsync($"{b}/atlas-imports/drift?from={id}&to={second.GetProperty("id").GetString()}", Token),
            HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Off_domain_urls_are_refused_before_any_download_and_imports_need_a_token()
    {
        var client = host.CreateAuthenticatedClient();
        var url = $"/api/projects/{(await host.SeedProjectAsync()).Id}";
        var before = host.Archives.Downloads;

        await Refused(await ImportAsync(client, url, "https://example.com/owner/Project", CommitA),
            HttpStatusCode.BadRequest, "ATLAS_IMPORT_INPUT_INVALID");
        await Refused(await ImportAsync(client, url, "https://github.com/example/Project", "main"),
            HttpStatusCode.BadRequest, "ATLAS_IMPORT_INPUT_INVALID");
        var unauthenticated = await host.CreateClient().GetAsync(url + "/atlas-imports", Token);

        Assert.Equal(before, host.Archives.Downloads);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
    }

    [Fact]
    public async Task A_project_can_import_at_most_four_commits()
    {
        var client = host.CreateAuthenticatedClient();
        var url = $"/api/projects/{(await host.SeedProjectAsync()).Id}";
        foreach (var c in "1234")
        {
            await Json(await ImportAsync(client, url, "https://github.com/example/Project", new string(c, 40)));
        }

        await Refused(await ImportAsync(client, url, "https://github.com/example/Project", new string('5', 40)),
            HttpStatusCode.Conflict, "ATLAS_IMPORT_LIMIT");
        await Json(await ImportAsync(client, url, "https://github.com/example/Project", new string('1', 40))); // Still idempotent.
    }

    [Fact]
    public async Task Unity_static_profile_is_project_scoped_and_never_claims_runtime_verification()
    {
        var client = host.CreateAuthenticatedClient();
        var project = await host.SeedProjectAsync("Unity static profile");
        host.Archives.Served = FixtureArchiveDownloader.Build(
            ("Unity-root/ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 6000.7.1f1\n"),
            ("Unity-root/Packages/manifest.json", "{\"dependencies\":{\"com.unity.textmeshpro\":\"3.0.6\"}}"),
            ("Unity-root/Packages/packages-lock.json", "{\"dependencies\":{\"com.unity.textmeshpro\":{\"version\":\"3.0.6\",\"source\":\"registry\",\"hash\":\"abc\"}}}"),
            ("Unity-root/Assets/Main.unity", "%YAML 1.1\n"));

        var imported = await Json(await ImportAsync(client, $"/api/projects/{project.Id}",
            "https://github.com/example/UnityProject", new string('c', 40)));
        var report = await client.GetFromJsonAsync<JsonElement>(
            $"/api/projects/{project.Id}/atlas-imports/{imported.GetProperty("id").GetString()}/unity-static-profile", Token);

        Assert.Equal("unity-static-v1", report.GetProperty("profileId").GetString());
        Assert.Equal("6000.7.1f1", report.GetProperty("editorVersion").GetString());
        Assert.Equal("NOT_RUNTIME_VERIFIED", report.GetProperty("verificationStatus").GetString());
        Assert.False(report.GetProperty("executionAvailable").GetBoolean());
        Assert.Single(report.GetProperty("packages").EnumerateArray());
    }
}
