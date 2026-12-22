using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Tests.Shared;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

public sealed class DraftEndpointTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A project with an approved specification and architecture; returns what a draft must bind.</summary>
    private async Task<(HttpClient Client, string Url, int Version, string Sha, string Architecture)> ReadyAsync()
    {
        var (client, url, version, sha) = await ApprovedAsync(host);
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var readiness = await client.GetFromJsonAsync<JsonElement>(url + "/architecture-readiness", Token);
        return (client, url, version, sha, readiness.GetProperty("architectureSha256").GetString()!);
    }

    private static async Task<JsonElement> DraftToEndAsync(HttpClient client, string url, int version, string sha, string architecture)
    {
        var started = await client.PostAsJsonAsync(url + "/draft-build",
            new { specificationVersion = version, specificationSha256 = sha, architectureSha256 = architecture }, Token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < TestLimits.Stuck)
        {
            var latest = (await client.GetFromJsonAsync<JsonElement>(url + "/draft-build", Token)).GetProperty("snapshot");
            if (latest.GetProperty("job").GetProperty("state").GetString() != "Running")
            {
                return latest;
            }

            await Task.Delay(50, Token);
        }

        throw new TimeoutException("The draft did not stop.");
    }

    [Fact]
    public async Task Approved_spec_and_architecture_become_a_downloadable_draft()
    {
        var (client, url, version, sha, architecture) = await ReadyAsync();

        var draft = await DraftToEndAsync(client, url, version, sha, architecture);
        var zip = await client.GetAsync($"{url}/draft-build/{draft.GetProperty("job").GetProperty("id").GetString()}/zip", Token);

        Assert.Equal(("Generated", architecture), (draft.GetProperty("job").GetProperty("state").GetString(),
            draft.GetProperty("job").GetProperty("architectureSha256").GetString()));
        Assert.Equal(["BuildAccepted", "ArchitectureBound", "ModelPlanning", "PlanAccepted", "FileStarted", "FileSaved",
            "FileStarted", "FileSaved", "StaticChecking", "DraftGenerated"],
            draft.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("kind").GetString()));
        Assert.Equal(["index.html", "app.js"], draft.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("path").GetString()));
        using var archive = new ZipArchive(await zip.Content.ReadAsStreamAsync(Token));
        Assert.Equal(2, archive.Entries.Count);
        Assert.Contains(host.Chat.SystemPrompts, p => p.Contains("SOURCE FILE MANIFEST", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_malformed_manifest_gets_exactly_one_correction()
    {
        var (client, url, version, sha, architecture) = await ReadyAsync();
        host.Chat.ManifestReplies.Enqueue("""{"summary":"Plan","tasks":[]}""");

        var corrected = await DraftToEndAsync(client, url, version, sha, architecture);
        host.Chat.ManifestReplies.Enqueue("[]");
        host.Chat.ManifestReplies.Enqueue("[]");
        var failed = await DraftToEndAsync(client, url, version, sha, architecture);

        Assert.Equal("Generated", corrected.GetProperty("job").GetProperty("state").GetString());
        Assert.Contains(corrected.GetProperty("events").EnumerateArray(), e => e.GetProperty("kind").GetString() == "PlanCorrectionRequested");
        Assert.Equal(("Failed", "INVALID_PROJECT_PLAN"), (failed.GetProperty("job").GetProperty("state").GetString(),
            failed.GetProperty("job").GetProperty("errorCode").GetString()));
        Assert.Empty(failed.GetProperty("files").EnumerateArray());
    }

    [Fact]
    public async Task Drafts_bind_the_exact_architecture_and_unfinished_drafts_cannot_be_downloaded()
    {
        var (client, url, version, sha, _) = await ReadyAsync();

        await Refused(await client.PostAsJsonAsync(url + "/draft-build",
            new { specificationVersion = version, specificationSha256 = sha }, Token), HttpStatusCode.Conflict, "ARCHITECTURE_CONFLICT");
        await Refused(await client.PostAsJsonAsync(url + "/draft-build",
            new { specificationVersion = version, specificationSha256 = new string('0', 64) }, Token),
            HttpStatusCode.Conflict, "SPECIFICATION_CONFLICT");
        await Refused(await client.GetAsync($"{url}/draft-build/{new string('a', 32)}/zip", Token), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Html_preview_is_one_validated_static_page_from_an_allowed_model()
    {
        var client = host.CreateAuthenticatedClient();
        var url = $"/api/projects/{(await host.SeedProjectAsync()).Id}";

        var empty = await client.GetFromJsonAsync<JsonElement>(url + "/html", Token);
        var created = await client.PostAsJsonAsync(url + "/html", new { model = (string?)null }, Token);
        var latest = await client.GetFromJsonAsync<JsonElement>(url + "/html", Token);

        Assert.False(empty.GetProperty("available").GetBoolean());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(("qwen3.5:4b", true), (latest.GetProperty("artifact").GetProperty("model").GetString(),
            latest.GetProperty("artifact").GetProperty("html").GetString()!.StartsWith("<!DOCTYPE html>", StringComparison.Ordinal)));
        await Refused(await client.PostAsJsonAsync(url + "/html", new { model = "qwen3-coder:30b" }, Token),
            HttpStatusCode.BadRequest, "INVALID_INPUT");
    }
}
