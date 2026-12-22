using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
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
    private static async Task<JsonElement> RunToEndAsync(HttpClient client, string url, string planSha,
        TestHost? qualificationHost = null)
    {
        var started = await client.PostAsJsonAsync(url + "/engineering-runs", new { planRevision = 1, planSha256 = planSha }, Token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("run").GetProperty("id").GetString();
        if (qualificationHost is not null)
        {
            // Use the same durable completion mechanism as the existing Lead/QA
            // fixtures and AO2 performance qualification, not timer-rounded polling.
            JobId jobId;
            var project = ProjectId.Parse(url.Split('/')[^1]);
            await using (var db = await qualificationHost.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
            {
                var admitted = await db.EngineeringRuns.AsNoTracking()
                    .SingleAsync(r => r.ProjectId == project && r.Id == runId, Token);
                jobId = admitted.JobId ?? throw new InvalidOperationException("Expected an admitted engineering job.");
            }

            var finished = await qualificationHost.Services.GetRequiredService<IJobQueue>().WaitAsync(jobId, Token)
                .WaitAsync(TestLimits.Stuck, Token);
            Assert.Equal(JobState.Succeeded, finished.State);
            return await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{runId}", Token);
        }

        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < TestLimits.Stuck)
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
    public Task Approved_plan_becomes_saved_unverified_source_with_ledger_and_messages() =>
        CheckApprovedPlanWorkflowAsync(waitForDurableJob: false);

    // Qualification shares every original API/readback and authority assertion.
    internal async Task CheckApprovedPlanWorkflowAsync(bool waitForDurableJob)
    {
        var (client, url, planSha) = await PlannedAsync();

        var run = await RunToEndAsync(client, url, planSha, waitForDurableJob ? host : null);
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
    public async Task Interrupted_engineering_run_is_not_run_again_and_its_late_reply_saves_nothing()
    {
        var (client, url, planSha) = await PlannedAsync();
        var gate = new ScriptedChat.ReplyGate();
        host.Chat.EngineerGate = gate;
        var callsBefore = host.Chat.EngineerCalls;
        try
        {
            var started = await client.PostAsJsonAsync(url + "/engineering-runs", new { planRevision = 1, planSha256 = planSha }, Token);
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("run").GetProperty("id").GetString()!;
            await gate.Entered.Task.WaitAsync(TestLimits.Stuck, Token);
            Assert.Equal(callsBefore + 1, host.Chat.EngineerCalls);
            var kindsBefore = (await client.GetFromJsonAsync<JsonElement>(url + "/engineering-messages", Token))
                .GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("kind").GetString()).ToArray();

            // Startup recovery, in the same order the host runs it, while the engineer call is still in flight.
            await host.Services.GetRequiredService<JobRunner>().RecoverAsync(Token);
            await host.Services.GetRequiredService<EngineeringService>().RecoverAsync(Token);

            // The answer that was in flight before the restart arrives now. It must not save anything.
            gate.Release.TrySetResult();
            JsonElement run = default;
            var waited = Stopwatch.StartNew();
            while (waited.Elapsed < TestLimits.Stuck)
            {
                run = await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{runId}", Token);
                if (run.GetProperty("run").GetProperty("state").GetString() != "Running")
                {
                    break;
                }

                await Task.Delay(50, Token);
            }

            Assert.Equal("Interrupted", run.GetProperty("run").GetProperty("state").GetString());
            Assert.Equal(callsBefore + 1, host.Chat.EngineerCalls); // No replay of the interrupted call.
            Assert.Empty(run.GetProperty("files").EnumerateArray());
            var kindsAfter = (await client.GetFromJsonAsync<JsonElement>(url + "/engineering-messages", Token))
                .GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("kind").GetString()).ToArray();
            Assert.Equal(kindsBefore, kindsAfter);
        }
        finally
        {
            host.Chat.EngineerGate = null;
        }
    }

    [Fact]
    public async Task Resumed_run_carries_completed_work_and_does_not_run_it_again()
    {
        var gate = new ScriptedChat.ReplyGate();
        host.Chat.PlanReply = ScriptedChat.TwoTaskPlan;
        host.Chat.EngineerScript.Enqueue((ScriptedChat.Implementation, null));
        host.Chat.EngineerScript.Enqueue((ScriptedChat.AppReply, gate));
        var callsBefore = host.Chat.EngineerCalls;
        try
        {
            var (client, url, planSha) = await PlannedAsync();
            var started = await client.PostAsJsonAsync(url + "/engineering-runs", new { planRevision = 1, planSha256 = planSha }, Token);
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("run").GetProperty("id").GetString()!;
            await gate.Entered.Task.WaitAsync(TestLimits.Stuck, Token);
            Assert.Equal(callsBefore + 2, host.Chat.EngineerCalls); // Task one is saved; task two is in flight.

            // Startup recovery, then the in-flight answer for task two arrives late.
            await host.Services.GetRequiredService<JobRunner>().RecoverAsync(Token);
            await host.Services.GetRequiredService<EngineeringService>().RecoverAsync(Token);
            gate.Release.TrySetResult();
            var interrupted = await WaitForStopAsync(client, url, runId);
            Assert.Equal("Interrupted", interrupted.GetProperty("run").GetProperty("state").GetString());
            Assert.Equal(["index.html"], FilePaths(interrupted));

            // The owner resumes. Task one is carried as saved; only task two is generated again.
            host.Chat.EngineerScript.Enqueue((ScriptedChat.AppReply, null));
            var resumed = await client.PostAsJsonAsync(url + "/engineering-runs",
                new { planRevision = 1, planSha256 = planSha, resumeRunId = runId }, Token);
            Assert.Equal(HttpStatusCode.Accepted, resumed.StatusCode);
            var resumedId = (await resumed.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("run").GetProperty("id").GetString()!;
            var finished = await WaitForStopAsync(client, url, resumedId);
            Assert.Equal("Generated", finished.GetProperty("run").GetProperty("state").GetString());
            Assert.Equal(callsBefore + 3, host.Chat.EngineerCalls);
            Assert.Equal(["app.js", "index.html"], FilePaths(finished));

            var messages = await client.GetFromJsonAsync<JsonElement>(url + "/engineering-messages", Token);
            Assert.DoesNotContain(messages.GetProperty("messages").EnumerateArray(),
                m => m.GetProperty("runId").GetString() == resumedId && m.GetProperty("workItemId").GetString() == "notes-page");
        }
        finally
        {
            host.Chat.EngineerScript.Clear();
            host.Chat.EngineerGate = null;
            host.Chat.PlanReply = ScriptedChat.Plan;
        }
    }

    private const string TaskMarkupFirst = """
        {"summary":"Creates the notes status output.","files":[{"path":"index.html","purpose":"Browser entry point",
          "content":"<!doctype html><output id=\"status\">Ready</output>"}],"verificationNotes":[]}
        """;
    private const string TaskMarkupRegression = """
        {"summary":"Adds the saved notes section.","files":[{"path":"index.html","purpose":"Browser entry point",
          "content":"<!doctype html><section aria-label=\"Saved notes\">private-rejected-canary</section>"}],"verificationNotes":[]}
        """;
    private const string TaskMarkupBoth = """
        {"summary":"Extends the existing notes page.","files":[{"path":"index.html","purpose":"Browser entry point",
          "content":"<!doctype html><output id=\"status\">Ready</output><section aria-label=\"Saved notes\"></section>"}],"verificationNotes":[]}
        """;

    private static string TaskMarkupPlan() => ScriptedChat.TwoTaskPlan.Replace("\"Open the page and add a note\"",
        "\"Task source contract: v1|notes-page|1|index.html|output|id|status\", " +
        "\"Task source contract: v1|notes-logic|1|index.html|section|aria-label|Saved notes\"", StringComparison.Ordinal);

    [Fact]
    public async Task Task_source_contract_host_only_persists_corrected_source_and_accepted_provenance()
    {
        host.Chat.PlanReply = TaskMarkupPlan();
        host.Chat.EngineerScript.Enqueue((ScriptedChat.Implementation, null));
        host.Chat.EngineerScript.Enqueue((TaskMarkupFirst, null));
        host.Chat.EngineerScript.Enqueue((TaskMarkupRegression, null));
        host.Chat.EngineerScript.Enqueue((TaskMarkupBoth, null));
        var callsBefore = host.Chat.EngineerCalls;
        try
        {
            var (client, url, planSha) = await PlannedAsync();
            var run = await RunToEndAsync(client, url, planSha);
            Assert.Equal("Generated", run.GetProperty("run").GetProperty("state").GetString());
            Assert.Equal(callsBefore + 4, host.Chat.EngineerCalls);
            var runId = run.GetProperty("run").GetProperty("id").GetString()!;
            var rejects = run.GetProperty("events").EnumerateArray()
                .Where(item => item.GetProperty("kind").GetString() == "EngineerOutputRejected").ToArray();
            Assert.Equal(2, rejects.Length);
            Assert.All(rejects, item => Assert.Contains("TASK_SOURCE_CONTRACT",
                item.GetProperty("detail").GetString()!, StringComparison.Ordinal));
            Assert.DoesNotContain("private-rejected-canary", run.GetRawText(), StringComparison.Ordinal);
            var ledger = await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{runId}/atlas-events", Token);
            Assert.Equal(2, ledger.GetProperty("events").GetArrayLength());
            await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
            Assert.Equal(2, await db.EngineeringSourceProvenance.CountAsync(item => item.RunId == runId, Token));
        }
        finally
        {
            host.Chat.EngineerScript.Clear();
            host.Chat.PlanReply = ScriptedChat.Plan;
        }
    }

    [Fact]
    public async Task Task_source_contract_host_exhaustion_preserves_completed_source_and_does_not_replay()
    {
        host.Chat.PlanReply = TaskMarkupPlan();
        host.Chat.EngineerScript.Enqueue((TaskMarkupFirst, null));
        for (var attempt = 0; attempt < 3; attempt++)
        {
            host.Chat.EngineerScript.Enqueue((TaskMarkupRegression, null));
        }

        var callsBefore = host.Chat.EngineerCalls;
        try
        {
            var (client, url, planSha) = await PlannedAsync();
            var run = await RunToEndAsync(client, url, planSha);
            var id = run.GetProperty("run").GetProperty("id").GetString()!;
            Assert.Equal("Failed", run.GetProperty("run").GetProperty("state").GetString());
            Assert.Equal("MODEL_OUTPUT_REJECTED", run.GetProperty("run").GetProperty("errorCode").GetString());
            Assert.Equal(callsBefore + 4, host.Chat.EngineerCalls);
            Assert.Equal(["Completed", "Failed"], run.GetProperty("tasks").EnumerateArray()
                .Select(task => task.GetProperty("state").GetString()));
            Assert.Equal(3, run.GetProperty("events").EnumerateArray()
                .Count(item => item.GetProperty("kind").GetString() == "EngineerOutputRejected"));
            var priorFiles = run.GetProperty("files").GetRawText();
            var ledger = await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{id}/atlas-events", Token);
            Assert.Single(ledger.GetProperty("events").EnumerateArray());
            await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
            Assert.Single(await db.EngineeringSourceProvenance.Where(item => item.RunId == id).ToListAsync(Token));

            await host.Services.GetRequiredService<JobRunner>().RecoverAsync(Token);
            await host.Services.GetRequiredService<EngineeringService>().RecoverAsync(Token);
            var after = await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{id}", Token);
            Assert.Equal(priorFiles, after.GetProperty("files").GetRawText());
            Assert.Equal(callsBefore + 4, host.Chat.EngineerCalls);
        }
        finally
        {
            host.Chat.EngineerScript.Clear();
            host.Chat.PlanReply = ScriptedChat.Plan;
        }
    }

    [Fact]
    public async Task Task_source_contract_host_independently_refuses_an_agent_that_bypasses_validation()
    {
        using var isolated = TestHost.Open(qualificationServices: services =>
            services.AddSingleton<ISoftwareEngineer>(new BypassingEngineer()));
        isolated.Chat.PlanReply = TaskMarkupPlan();
        var (client, url, version, sha) = await ApprovedAsync(isolated);
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var plan = await PlanAsync(client, url, version, sha);
        var result = await RunToEndAsync(client, url, plan.GetProperty("planSha256").GetString()!);
        var id = result.GetProperty("run").GetProperty("id").GetString()!;
        Assert.Equal("Failed", result.GetProperty("run").GetProperty("state").GetString());
        Assert.Equal("STATIC_VALIDATION_FAILED", result.GetProperty("run").GetProperty("errorCode").GetString());
        Assert.Empty(result.GetProperty("files").EnumerateArray());
        await using var db = await isolated.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.False(await db.EngineeringSourceProvenance.AnyAsync(item => item.RunId == id, Token));
    }

    private sealed class BypassingEngineer : ISoftwareEngineer
    {
        public Task<EngineeringResult> ImplementAsync(SoftwareEngineerRequest request, CancellationToken cancellation) =>
            Task.FromResult(new EngineeringResult(new CodingAssistant.Domain.Engineering.EngineeringChangeSet(
                "Returns otherwise well formed source.", [new("index.html", "Browser entry point", "<div>Missing required markup</div>")],
                []), Sha256Hex.Of("untrusted test candidate").Value));
    }

    [Fact]
    public async Task Engineering_messages_and_run_survive_a_restart_on_the_same_data_directory()
    {
        var first = TestHost.Open(retainDataDirectory: true);
        var projectUrl = "";
        var runId = "";
        var messagesBefore = default(JsonElement);
        try
        {
            var (client, url, version, sha) = await ApprovedAsync(first);
            projectUrl = url;
            await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
            await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
            var plan = await PlanAsync(client, url, version, sha);
            var ended = await RunToEndAsync(client, url, plan.GetProperty("planSha256").GetString()!);
            runId = ended.GetProperty("run").GetProperty("id").GetString()!;
            messagesBefore = await client.GetFromJsonAsync<JsonElement>(url + "/engineering-messages", Token);
        }
        finally
        {
            first.Dispose();
        }

        using var second = TestHost.Open(first.DataDirectory);
        using var restarted = second.CreateAuthenticatedClient();
        var messagesAfter = await restarted.GetFromJsonAsync<JsonElement>(projectUrl + "/engineering-messages", Token);
        var run = await restarted.GetFromJsonAsync<JsonElement>($"{projectUrl}/engineering-runs/{runId}", Token);

        var before = DescribeMessages(messagesBefore);
        Assert.NotEmpty(before);
        Assert.Equal(before, DescribeMessages(messagesAfter));
        Assert.Equal("Generated", run.GetProperty("run").GetProperty("state").GetString());
        Assert.Equal(["index.html"], FilePaths(run));
    }

    private static string[] DescribeMessages(JsonElement messages) =>
        messages.GetProperty("messages").EnumerateArray().Select(m =>
            $"{m.GetProperty("sequence")}|{m.GetProperty("kind").GetString()}|{m.GetProperty("runId").GetString()}|{m.GetProperty("workItemId").GetString()}")
            .ToArray();

    private static string[] FilePaths(JsonElement run) =>
        run.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("path").GetString()!)
            .OrderBy(p => p, StringComparer.Ordinal).ToArray();

    private static async Task<JsonElement> WaitForStopAsync(HttpClient client, string url, string runId)
    {
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < TestLimits.Stuck)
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
    public async Task Resume_is_refused_while_the_run_is_still_running()
    {
        var gate = new ScriptedChat.ReplyGate();
        host.Chat.EngineerGate = gate;
        try
        {
            var (client, url, planSha) = await PlannedAsync();
            var started = await client.PostAsJsonAsync(url + "/engineering-runs", new { planRevision = 1, planSha256 = planSha }, Token);
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("run").GetProperty("id").GetString()!;
            await gate.Entered.Task.WaitAsync(TestLimits.Stuck, Token);

            await Refused(await client.PostAsJsonAsync(url + "/engineering-runs",
                new { planRevision = 1, planSha256 = planSha, resumeRunId = runId }, Token), HttpStatusCode.Conflict, "RESUME_NOT_AVAILABLE");

            gate.Release.TrySetResult();
            var finished = await WaitForStopAsync(client, url, runId);
            Assert.Equal("Generated", finished.GetProperty("run").GetProperty("state").GetString());
        }
        finally
        {
            host.Chat.EngineerGate = null;
        }
    }

    [Fact]
    public async Task Messages_for_an_unknown_project_are_not_returned()
    {
        using var client = host.CreateAuthenticatedClient();
        var unknown = HexId.New();

        await Refused(await client.GetAsync($"/api/projects/{unknown}/engineering-messages", Token), HttpStatusCode.NotFound, "NOT_FOUND");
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
