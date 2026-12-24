using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Domain.Primitives;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>From the owner's words to a saved patch, over the real API and database with a scripted model.</summary>
public sealed class ProjectChangeEndpointTests : IDisposable
{
    private readonly TestHost _host = TestHost.Open();

    public ProjectChangeEndpointTests() => _host.Archives.Served = FixtureArchiveDownloader.Build(("r/App/Program.cs", "var app = 1;\n"));

    public void Dispose() => _host.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<(HttpClient Client, string Url, string Revision)> OpenedAsync()
    {
        var client = _host.CreateAuthenticatedClient();
        var opened = await Json(await client.PostAsJsonAsync("/api/projects/open-github",
            new { requestId = HexId.New(), repositoryUrl = "https://github.com/example/Project", commitSha = new string('a', 40) }, Token));
        var import = opened.GetProperty("import");
        return (client, $"/api/projects/{opened.GetProperty("projectId").GetString()}/atlas-imports/{import.GetProperty("id").GetString()}/changes",
            import.GetProperty("sourceRevision").GetString()!);
    }

    private static async Task<JsonElement> EndedAsync(HttpClient client, string url)
    {
        for (var i = 0; i < 200; i++)
        {
            var change = (await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("changes")[0];
            if (change.GetProperty("status").GetString() != "Running")
            {
                return change;
            }

            await Task.Delay(50, Token);
        }

        throw new TimeoutException("The change did not end.");
    }

    [Fact]
    public async Task The_owners_words_become_a_patch_and_the_import_stays_as_it_is()
    {
        var (client, url, revision) = await OpenedAsync();
        _host.Chat.ChangeReplies.Enqueue("""{"files":["App/Program.cs"]}""");
        _host.Chat.ChangeReplies.Enqueue("""{"summary":"The app starts with two.","edits":[{"path":"App/Program.cs","oldText":"var app = 1;","newText":"var app = 2;"}]}""");

        await Json(await client.PostAsJsonAsync(url, new { sourceRevision = revision, request = "Start the app with two." }, Token));
        var change = await EndedAsync(client, url);

        Assert.Equal(("Proposed", "The app starts with two."), (change.GetProperty("status").GetString(), change.GetProperty("summary").GetString()));
        Assert.EndsWith("@@ -1,1 +1,1 @@\n-var app = 1;\n+var app = 2;\n", change.GetProperty("patch").GetString(), StringComparison.Ordinal);
        var file = await Json(await client.GetAsync(url.Replace("/changes", "/file?path=App/Program.cs", StringComparison.Ordinal), Token));
        Assert.Contains("var app = 1;", file.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wrong_version_or_an_empty_request_starts_nothing()
    {
        var (client, url, revision) = await OpenedAsync();

        await Refused(await client.PostAsJsonAsync(url, new { sourceRevision = new string('0', 64), request = "Start the app with two." }, Token),
            HttpStatusCode.Conflict, "STALE_REVISION");
        Assert.False((await client.PostAsJsonAsync(url, new { sourceRevision = revision, request = " " }, Token)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _host.CreateClient().GetAsync(url, Token)).StatusCode);
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("changes").GetArrayLength());
    }
}
