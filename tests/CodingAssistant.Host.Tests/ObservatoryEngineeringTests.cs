using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

public sealed class ObservatoryEngineeringTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Operational_invocation_history_correlates_actual_engineering_job_and_source_commit(bool terminalRejection)
    {
        using var host = new TestHost { ObservatoryEnabled = true };
        if (terminalRejection)
        {
            host.Chat.EngineerReply = "private-canary invalid response";
        }
        else
        {
            host.Chat.PlanReply = ScriptedChat.TwoTaskPlan;
            host.Chat.EngineerScript.Enqueue((ScriptedChat.Implementation, null));
            host.Chat.EngineerScript.Enqueue(("""{"toolRequest":{"name":"atlas.find_symbols","argument":"private-canary"}}""", null));
            host.Chat.EngineerScript.Enqueue(("private-canary invalid response", null));
            host.Chat.EngineerScript.Enqueue((ScriptedChat.AppReply, null));
        }

        var (client, url, version, sha) = await ApprovedAsync(host);
        using var authenticated = client;
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var plan = await PlanAsync(client, url, version, sha);
        var started = await client.PostAsJsonAsync(url + "/engineering-runs", new
        {
            planRevision = 1,
            planSha256 = plan.GetProperty("planSha256").GetString(),
        }, Token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("run").GetProperty("id").GetString()!;
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var run = await context.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, Token);
        var job = run.JobId ?? throw new InvalidOperationException("Missing attached engineering job.");
        await host.Services.GetRequiredService<IJobQueue>().WaitAsync(job, Token).WaitAsync(TestLimits.Stuck, Token);

        var completed = await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{runId}", Token);
        Assert.Equal(terminalRejection ? "Failed" : "Generated", completed.GetProperty("run").GetProperty("state").GetString());
        var historyPath = url + "/observatory/invocations";
        var history = await client.GetFromJsonAsync<JsonElement>(historyPath, Token);
        var watermark = history.GetProperty("watermark").GetInt64();
        var entries = history.GetProperty("invocations").EnumerateArray().ToArray();
        Assert.Equal(terminalRejection ? 1 : 2, entries.Length);
        var chosenTask = terminalRejection ? "notes-page" : "notes-logic";
        var traces = new List<JsonElement>();
        foreach (var entry in entries)
        {
            var id = entry.GetProperty("invocationId").GetString();
            var page = await client.GetFromJsonAsync<JsonElement>($"{historyPath}/{id}?watermark={watermark}", Token);
            Assert.Equal(JsonValueKind.Null, page.GetProperty("nextAfter").ValueKind);
            var rows = page.GetProperty("events").EnumerateArray().ToArray();
            Assert.NotEmpty(rows);
            Assert.All(rows, row =>
            {
                Assert.Equal(id, row.GetProperty("referenceId").GetString());
                var binding = row.GetProperty("payload").GetProperty("workBinding");
                Assert.Equal(runId, binding.GetProperty("runId").GetString());
                Assert.Equal(job.Value, binding.GetProperty("jobId").GetString());
                Assert.DoesNotContain("private-canary", row.GetRawText(), StringComparison.Ordinal);
            });
            if (rows[0].GetProperty("payload").GetProperty("workBinding").GetProperty("workItemId").GetString() == chosenTask)
            {
                traces.AddRange(rows);
            }
        }

        Assert.NotEmpty(traces);
        var stages = traces.Select(row => row.GetProperty("payload").GetProperty("stage").GetString()).ToArray();
        Assert.Equal("InvocationStarted", stages[0]);
        Assert.Equal(terminalRejection ? "InvocationStopped" : "CandidateAccepted", stages[^1]);
        var rounds = traces.Where(row => row.GetProperty("payload").GetProperty("stage").GetString() == "RoundStarted")
            .Select(row => row.GetProperty("payload")).ToArray();
        Assert.Equal([1, 2, 3], rounds.Select(row => row.GetProperty("round").GetInt32()));
        Assert.Equal(terminalRejection ? new[] { 1, 2, 3 } : new[] { 1, 1, 2 },
            rounds.Select(row => row.GetProperty("attempt").GetInt32()));
        var leaseIds = traces.Where(row => row.GetProperty("payload").GetProperty("stage").GetString() == "LeaseLinked")
            .Select(row => row.GetProperty("payload").GetProperty("leaseId").GetString()).ToArray();
        Assert.Equal(3, leaseIds.Length);
        Assert.Equal(3, leaseIds.Distinct().Count());
        Assert.All(leaseIds, id => Assert.True(HexId.IsValid(id)));
        var writes = await context.EngineeringSourceWrites.AsNoTracking().Where(w => w.RunId == runId).ToListAsync(Token);
        var provenance = await context.EngineeringSourceProvenance.AsNoTracking().Where(p => p.RunId == runId).ToListAsync(Token);
        var rejected = traces.Where(row => row.GetProperty("payload").GetProperty("stage").GetString() == "ValidationRejected")
            .Select(row => row.GetProperty("payload").GetProperty("decision")).ToArray();
        Assert.Equal(terminalRejection ? 3 : 1, rejected.Length);
        Assert.All(rejected, decision => Assert.Equal("JSON_SYNTAX", decision.GetProperty("category").GetString()));
        Assert.Equal(!terminalRejection, rejected[^1].GetProperty("willRetry").GetBoolean());
        Assert.Equal(terminalRejection ? 2 : 1, stages.Count(stage => stage == "CorrectionAppended"));
        if (terminalRejection)
        {
            Assert.Equal("MODEL_OUTPUT_REJECTED", traces[^1].GetProperty("payload").GetProperty("decision").GetProperty("code").GetString());
            Assert.DoesNotContain("CandidateAccepted", stages);
            Assert.Empty(writes);
            Assert.Empty(provenance);
            Assert.Empty(completed.GetProperty("files").EnumerateArray());
        }
        else
        {
            var consultation = Assert.Single(traces, row => row.GetProperty("payload").GetProperty("stage").GetString() == "ConsultationAppended");
            var decision = consultation.GetProperty("payload").GetProperty("decision");
            Assert.Equal("atlas.find_symbols", decision.GetProperty("tool").GetString());
            Assert.True(Sha256Hex.IsValid(decision.GetProperty("sourceRevision").GetString()));
            Assert.Equal(0, decision.GetProperty("resultCount").GetInt32());
            Assert.Equal(1, decision.GetProperty("consultationOrdinal").GetInt32());
            Assert.Equal(2, decision.GetProperty("consultationLimit").GetInt32());
            Assert.Equal("Accepted", traces[^1].GetProperty("payload").GetProperty("decision").GetProperty("outcome").GetString());
            Assert.Contains("CorrectionAppended", stages);
            Assert.Equal(2, writes.Count);
            Assert.Equal(2, provenance.Count);
            var proof = Assert.Single(provenance, p => p.WorkItemId == chosenTask);
            Assert.Equal(leaseIds[^1], proof.LeaseId);
            var write = Assert.Single(writes, w => w.LeaseId == proof.LeaseId);
            var receipt = await client.GetFromJsonAsync<JsonElement>($"{url}/observatory/source-writes/{proof.LeaseId}", Token);
            Assert.Equal(write.Sequence, receipt.GetProperty("sequence").GetInt64());
            Assert.Equal(write.AfterSourceSha256, receipt.GetProperty("afterSourceSha256").GetString());
            Assert.Equal("PersistedNotVerified", receipt.GetProperty("status").GetString());
            Assert.Equal(Sha256Hex.Of(ScriptedChat.AppReply).Value, receipt.GetProperty("responseSha256").GetString());
            Assert.Contains(completed.GetProperty("events").EnumerateArray(), e => e.GetProperty("kind").GetString() == "EngineerAtlasInspected");
            Assert.Contains(completed.GetProperty("events").EnumerateArray(), e => e.GetProperty("kind").GetString() == "EngineerOutputRejected");
        }

        foreach (var rejectedLease in terminalRejection ? leaseIds : leaseIds[..^1])
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{url}/observatory/source-writes/{rejectedLease}", Token)).StatusCode);
        }
    }
}
