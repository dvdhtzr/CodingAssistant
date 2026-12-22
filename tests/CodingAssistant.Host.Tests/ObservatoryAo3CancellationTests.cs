using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>Verifies AO3 cancellation safety: interrupted runs are marked correctly, and
/// browser-side live-round disconnects cannot cancel active inference.</summary>
public sealed class ObservatoryAo3CancellationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Cancelled_engineering_job_is_marked_interrupted_with_no_source_writes()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new SemaphoreSlim(0, 1);
        var qualification = new EngineerProtocolQualification(
            "qwen2.5-coder:14b", Sha256Hex.Of("test-digest").Value, "0.99.0", true, true,
            EngineerProtocolQualification.CurrentContractRevision, Sha256Hex.Of("test-only").Value);

        using var host = new TestHost
        {
            ObservatoryEnabled = true,
            QualificationServices = services =>
            {
                services.AddSingleton<IEngineerProtocolAdmission>(new FakeAdmission(qualification));
                services.AddSingleton<IQualifiedInitialEngineer>(new BlockingEngineer(gate, entered));
                services.AddSingleton<IQualifiedEngineerCommit>(new NoOpCommit());
            },
        };

        var (client, url, version, sha) = await ApprovedAsync(host);
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var plan = await PlanAsync(client, url, version, sha);

        using var setModel = await client.PutAsJsonAsync(url + "/agent-models/SoftwareEngineer",
            new { model = "qwen2.5-coder:14b" }, Token);
        setModel.EnsureSuccessStatusCode();

        using var started = await client.PostAsJsonAsync(url + "/engineering-runs",
            new { planRevision = 1, planSha256 = plan.GetProperty("planSha256").GetString() }, Token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("run").GetProperty("id").GetString()!;

        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var runRow = await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, Token);
        var job = runRow.JobId ?? throw new InvalidOperationException("Missing job id.");

        await entered.Task.WaitAsync(TestLimits.Stuck, Token);
        await host.Services.GetRequiredService<IJobQueue>().CancelAsync(job, Token);
        await host.Services.GetRequiredService<IJobQueue>().WaitAsync(job, Token).WaitAsync(TestLimits.Stuck, Token);

        var completed = await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{runId}", Token);
        Assert.Equal("Interrupted", completed.GetProperty("run").GetProperty("state").GetString());
        await using var db2 = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Empty(await db2.EngineeringSourceWrites.AsNoTracking().Where(w => w.RunId == runId).ToListAsync(Token));
    }

    [Fact]
    public async Task Live_endpoint_disconnect_does_not_cancel_active_round()
    {
        using var host = new TestHost { ObservatoryEnabled = true };
        host.Chat.PlanReply = ScriptedChat.TwoTaskPlan;
        host.Chat.EngineerScript.Enqueue((ScriptedChat.Implementation, null));
        host.Chat.EngineerScript.Enqueue((ScriptedChat.AppReply, null));

        var (client, url, version, sha) = await ApprovedAsync(host);
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var plan = await PlanAsync(client, url, version, sha);

        using var started = await client.PostAsJsonAsync(url + "/engineering-runs",
            new { planRevision = 1, planSha256 = plan.GetProperty("planSha256").GetString() }, Token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("run").GetProperty("id").GetString()!;

        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var runRow = await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, Token);
        var job = runRow.JobId ?? throw new InvalidOperationException("Missing job id.");

        // Simulate browser disconnect: open live-rounds, cancel immediately.
        using var liveCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(10));
        try
        {
            await client.GetAsync(url + "/observatory/live-rounds", liveCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Expected — browser disconnected.
        }

        // Run must still complete successfully regardless of the disconnected browser.
        await host.Services.GetRequiredService<IJobQueue>().WaitAsync(job, Token).WaitAsync(TestLimits.Stuck, Token);
        var completed = await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{runId}", Token);
        Assert.Equal("Generated", completed.GetProperty("run").GetProperty("state").GetString());
        await using var db2 = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Equal(2, await db2.EngineeringSourceWrites.AsNoTracking().CountAsync(w => w.RunId == runId, Token));
    }

    private sealed class FakeAdmission(EngineerProtocolQualification qualification) : IEngineerProtocolAdmission
    {
        public Task<EngineerProtocolQualification?> SelectAsync(string model, CancellationToken cancellation) =>
            Task.FromResult<EngineerProtocolQualification?>(
                string.Equals(model, qualification.Model, StringComparison.Ordinal) ? qualification : null);

        public Task RequireCurrentAsync(EngineerProtocolQualification q, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class BlockingEngineer(SemaphoreSlim gate, TaskCompletionSource entered) : IQualifiedInitialEngineer
    {
        public async Task<EngineeringResult> ImplementAsync(SoftwareEngineerRequest request,
            EngineerProtocolQualification qualification, CancellationToken cancellation)
        {
            entered.TrySetResult();
            await gate.WaitAsync(cancellation);
            throw new OperationCanceledException(cancellation);
        }
    }

    private sealed class NoOpCommit : IQualifiedEngineerCommit
    {
        public Task CommitAsync(EngineeringResult result, IAtlasLedger ledger, DateTimeOffset now, CancellationToken cancellation) =>
            Task.CompletedTask;
    }
}
