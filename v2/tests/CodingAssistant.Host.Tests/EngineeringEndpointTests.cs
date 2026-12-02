using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

public sealed class EngineeringEndpointTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A project with an approved plan; returns its URL, plan revision and hash.</summary>
    private async Task<(HttpClient Client, string Url, string PlanSha)> PlannedAsync()
    {
        var (client, url, version, sha) = await ApprovedAsync(host);
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var plan = await PlanAsync(client, url, version, sha);
        return (client, url, plan.GetProperty("planSha256").GetString()!);
    }

    /// <summary>Starts a run and waits (bounded) for the durable job to stop it.</summary>
    private static async Task<JsonElement> RunToEndAsync(HttpClient client, string url, string planSha)
    {
        var started = await client.PostAsJsonAsync(url + "/engineering-runs", new { planRevision = 1, planSha256 = planSha }, Token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("run").GetProperty("id").GetString();
        for (var i = 0; i < 200; i++)
        {
            var run = await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{runId}", Token);
            if (run.GetProperty("run").GetProperty("state").GetString() != "Running")
            {
                return run;
            }

            await Task.Delay(50, Token);
        }

        throw new TimeoutException("The engineering run did not stop.");
    }

    [Fact]
    public async Task Approved_plan_becomes_saved_unverified_source_with_ledger_and_messages()
    {
        var (client, url, planSha) = await PlannedAsync();

        var run = await RunToEndAsync(client, url, planSha);
        var id = run.GetProperty("run").GetProperty("id").GetString();
        var runUrl = $"{url}/engineering-runs/{id}";
        var messages = await client.GetFromJsonAsync<JsonElement>(url + "/engineering-messages", Token);
        var ledger = await client.GetFromJsonAsync<JsonElement>(runUrl + "/atlas-events", Token);
        var manifest = await client.GetFromJsonAsync<JsonElement>(runUrl + "/atlas/replay", Token);
        var frame = await client.GetFromJsonAsync<JsonElement>(runUrl + "/atlas/replay/1", Token);
        var readiness = await client.GetFromJsonAsync<JsonElement>(runUrl + "/source-readiness", Token);
        var atlas = await client.GetFromJsonAsync<JsonElement>(runUrl + "/atlas", Token);
        var zip = await client.GetAsync(runUrl + "/zip", Token);
        var latest = await client.GetFromJsonAsync<JsonElement>(url + "/engineering-runs/latest", Token);
        var leases = await client.GetFromJsonAsync<JsonElement>(url + "/inference-leases", Token);

        Assert.Equal(("Generated", "SourceOnlyGenerated"), (run.GetProperty("run").GetProperty("state").GetString(),
            run.GetProperty("run").GetProperty("phase").GetString()));
        Assert.Equal("index.html", Assert.Single(run.GetProperty("files").EnumerateArray()).GetProperty("path").GetString());
        Assert.Equal(["TaskAssignment", "TaskCompleted"],
            messages.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("kind").GetString()));
        var change = Assert.Single(Assert.Single(ledger.GetProperty("events").EnumerateArray()).GetProperty("changes").EnumerateArray());
        Assert.Equal(("index.html", "Added"), (change.GetProperty("path").GetString(), change.GetProperty("kind").GetString()));
        Assert.Single(manifest.GetProperty("frames").EnumerateArray());
        Assert.Equal(id, frame.GetProperty("graph").GetProperty("runId").GetString());
        Assert.Equal("Generated", readiness.GetProperty("sourceState").GetString());
        Assert.Contains(atlas.GetProperty("nodes").EnumerateArray(), n => n.GetProperty("path").GetString() == "index.html");
        Assert.Equal("application/zip", zip.Content.Headers.ContentType?.MediaType);
        using (var archive = new ZipArchive(await zip.Content.ReadAsStreamAsync(Token)))
        {
            Assert.Equal("index.html", Assert.Single(archive.Entries).FullName);
        }

        Assert.Equal(id, latest.GetProperty("snapshot").GetProperty("run").GetProperty("id").GetString());
        var engineerLease = Assert.Single(leases.GetProperty("leases").EnumerateArray(),
            l => l.GetProperty("role").GetString() == "SoftwareEngineer");
        Assert.Equal(64, engineerLease.GetProperty("modelDigest").GetString()!.Length); // Observed before and after the call.
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            var provenance = await context.EngineeringSourceProvenance.SingleAsync(p => p.RunId == id, Token);
            Assert.Equal(engineerLease.GetProperty("id").GetString(), provenance.LeaseId);
        }

        Assert.Contains(host.Chat.SystemPrompts, p => p.Contains("You are the Software Engineer assigned ONE task", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rejected_output_stops_the_run_safely_with_receipts_and_no_download()
    {
        var (client, url, planSha) = await PlannedAsync();
        host.Chat.EngineerReply = "not json";
        JsonElement run;
        try
        {
            run = await RunToEndAsync(client, url, planSha);
        }
        finally
        {
            host.Chat.EngineerReply = ScriptedChat.Implementation;
        }

        var id = run.GetProperty("run").GetProperty("id").GetString();
        var zip = await client.GetAsync($"{url}/engineering-runs/{id}/zip", Token);

        Assert.Equal(("Failed", "MODEL_OUTPUT_REJECTED"), (run.GetProperty("run").GetProperty("state").GetString(),
            run.GetProperty("run").GetProperty("errorCode").GetString()));
        Assert.Equal(3, run.GetProperty("events").EnumerateArray().Count(e => e.GetProperty("kind").GetString() == "EngineerOutputRejected"));
        Assert.Equal("Failed", run.GetProperty("tasks")[0].GetProperty("state").GetString());
        Assert.Empty(run.GetProperty("files").EnumerateArray());
        await Refused(zip, HttpStatusCode.Conflict, "BUILD_NOT_COMPLETE");

        // Nothing was saved, so there is nothing to carry forward.
        await Refused(await client.PostAsJsonAsync(url + "/engineering-runs",
            new { planRevision = 1, planSha256 = planSha, resumeRunId = id }, Token), HttpStatusCode.Conflict, "RESUME_NOT_AVAILABLE");
    }

    [Fact]
    public async Task Runs_need_the_exact_current_approved_plan()
    {
        var (client, url, _, _) = await ApprovedAsync(host);
        await Refused(await client.PostAsJsonAsync(url + "/engineering-runs", new { planRevision = 1, planSha256 = new string('0', 64) }, Token),
            HttpStatusCode.Conflict, "PLAN_NOT_APPROVED");

        var (planned, plannedUrl, _) = await PlannedAsync();
        await Refused(await planned.PostAsJsonAsync(plannedUrl + "/engineering-runs", new { planRevision = 1, planSha256 = new string('0', 64) }, Token),
            HttpStatusCode.Conflict, "STALE_IMPLEMENTATION_PLAN");
        await Refused(await planned.PostAsJsonAsync(plannedUrl + "/engineering-runs", new { planRevision = 0, planSha256 = "x" }, Token),
            HttpStatusCode.BadRequest, "INVALID_INPUT");
        await Refused(await planned.GetAsync(plannedUrl + "/engineering-runs/" + new string('a', 32), Token),
            HttpStatusCode.NotFound, "NOT_FOUND");
    }
}
