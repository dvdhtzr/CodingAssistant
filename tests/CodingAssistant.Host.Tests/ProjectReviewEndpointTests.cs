using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Domain.Primitives;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>
/// From the owner's question to a saved review, over the real API and database with a scripted model.
/// What is checked here is that a review can only name places that are in the snapshot.
/// </summary>
public sealed class ProjectReviewEndpointTests : IDisposable
{
    private readonly TestHost _host = TestHost.Open();

    public ProjectReviewEndpointTests() => _host.Archives.Served = FixtureArchiveDownloader.Build(
        ("r/App/Program.cs", "int Total(int[] values) => values.Sum();\n"));

    public void Dispose() => _host.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<(HttpClient Client, string Url, string Revision)> OpenedAsync()
    {
        var client = _host.CreateAuthenticatedClient();
        var opened = await Json(await client.PostAsJsonAsync("/api/projects/open-github",
            new { requestId = HexId.New(), repositoryUrl = "https://github.com/example/Project", commitSha = new string('a', 40) },
            Token));
        var import = opened.GetProperty("import");
        return (client,
            $"/api/projects/{opened.GetProperty("projectId").GetString()}/atlas-imports/{import.GetProperty("id").GetString()}/reviews",
            import.GetProperty("sourceRevision").GetString()!);
    }

    private static async Task<JsonElement> EndedAsync(HttpClient client, string url)
    {
        for (var i = 0; i < 200; i++)
        {
            var review = (await client.GetFromJsonAsync<JsonElement>(url, Token)).GetProperty("reviews")[0];
            if (review.GetProperty("status").GetString() != "Running")
            {
                return review;
            }

            await Task.Delay(50, Token);
        }

        throw new TimeoutException("The review did not end.");
    }

    [Fact]
    public async Task The_owners_question_becomes_places_in_the_snapshot_and_the_snapshot_stays_as_it_is()
    {
        var (client, url, revision) = await OpenedAsync();
        _host.Chat.ReviewReplies.Enqueue("""{"files":["App/Program.cs"]}""");
        _host.Chat.ReviewReplies.Enqueue("""
            {"summary":"The total is computed with Sum and nothing guards an empty array.",
            "findings":[{"path":"App/Program.cs","symbol":"Total"}],
            "verdicts":[{"claimId":"sums","verdict":"supported","path":"App/Program.cs"}]}
            """);

        await Json(await client.PostAsJsonAsync(url, new
        {
            sourceRevision = revision,
            request = "Tell me what is wrong with how the total is computed.",
            claims = new[] { new { id = "sums", text = "The total is a sum of the values" } },
        }, Token));
        var review = await EndedAsync(client, url);

        Assert.Equal("Reported", review.GetProperty("status").GetString());
        var finding = review.GetProperty("findings")[0];
        Assert.Equal(("App/Program.cs", "Total"),
            (finding.GetProperty("path").GetString(), finding.GetProperty("symbol").GetString()));
        var verdict = review.GetProperty("verdicts")[0];
        Assert.Equal(("sums", "Supported"),
            (verdict.GetProperty("claimId").GetString(), verdict.GetProperty("verdict").GetString()));

        // The snapshot is untouched: a review reads it and nothing else.
        var file = await Json(await client.GetAsync(
            url.Replace("/reviews", "/file?path=App/Program.cs", StringComparison.Ordinal), Token));
        Assert.Contains("values.Sum()", file.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_place_that_is_not_in_the_snapshot_is_never_saved()
    {
        var (client, url, revision) = await OpenedAsync();

        // Three answers, each naming something the snapshot does not contain: a file that is not there,
        // then a name that is not in the file it is reported against. The contract sends each back, and
        // when none is corrected the review fails rather than saving a statement about nothing.
        for (var i = 0; i < 3; i++)
        {
            _host.Chat.ReviewReplies.Enqueue("""{"files":["App/Program.cs"]}""");
            _host.Chat.ReviewReplies.Enqueue("""
                {"summary":"Something is wrong in a file that is not in this project at all.",
                "findings":[{"path":"App/Missing.cs","symbol":"Absent"}],"verdicts":[]}
                """);
        }

        await Json(await client.PostAsJsonAsync(url,
            new { sourceRevision = revision, request = "Tell me what is wrong with this project." }, Token));
        var review = await EndedAsync(client, url);

        Assert.NotEqual("Reported", review.GetProperty("status").GetString());
        Assert.Empty(review.GetProperty("findings").EnumerateArray());
    }

    [Fact]
    public async Task A_wrong_version_or_an_empty_question_starts_nothing()
    {
        var (client, url, revision) = await OpenedAsync();

        await Refused(await client.PostAsJsonAsync(url,
            new { sourceRevision = new string('0', 64), request = "Tell me what is wrong with this project." }, Token),
            HttpStatusCode.Conflict, "STALE_REVISION");
        Assert.False((await client.PostAsJsonAsync(url, new { sourceRevision = revision, request = " " }, Token))
            .IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _host.CreateClient().GetAsync(url, Token)).StatusCode);
    }
}
