using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodingAssistant.Agents;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Observatory;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Host.Composition;
using CodingAssistant.Host.Configuration;
using CodingAssistant.Infrastructure;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>Disposable model-free host composition. These synthetic qualifications cannot activate production.</summary>
[Collection("Protected capture lifecycle")]
public sealed partial class QualifiedInitialEngineerTests
{
    private const string Model = "qwen2.5-coder:14b";
    private const string LegacyTool = """{"toolRequest":{"name":"atlas.find_symbols","argument":"private-canary"}}""";
    private const string NativeTool = """{"done":true,"done_reason":"stop","message":{"role":"assistant","content":"","tool_calls":[{"function":{"index":0,"name":"atlas_find_symbols","arguments":{"query":"private-canary"}}}]}}""";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task Mode_matrix_keeps_source_and_provenance_equivalent_without_observer_authority(bool streaming, bool native, bool workspace)
    {
        var useQualified = streaming || native;
        using var transport = new FixtureTransport(streaming,
            Answer(ScriptedChat.Implementation), native ? NativeTool : Answer(LegacyTool),
            Answer("private-canary invalid response"), Answer(ScriptedChat.AppReply));
        using var host = FixtureHost(streaming, native, workspace, transport);
        host.Chat.PlanReply = ScriptedChat.TwoTaskPlan;
        host.Chat.EngineerScript.Enqueue((ScriptedChat.Implementation, null));
        host.Chat.EngineerScript.Enqueue((LegacyTool, null));
        host.Chat.EngineerScript.Enqueue(("private-canary invalid response", null));
        host.Chat.EngineerScript.Enqueue((ScriptedChat.AppReply, null));
        var (project, runId) = await RunAsync(host);
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var state = await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, Token);
        Assert.Equal(EngineeringRunStatus.Generated, state.Status);
        Assert.Equal("SourceOnlyGenerated", state.Phase);
        var files = await db.EngineeringRunFiles.AsNoTracking().Where(f => f.RunId == runId).OrderBy(f => f.Path).ToListAsync(Token);
        Assert.Equal(["app.js", "index.html"], files.Select(f => f.Path));
        var expectedFirst = CodingAssistant.Agents.Engineering.SoftwareEngineerContracts.Parse(ScriptedChat.Implementation).Files[0];
        var expectedLast = CodingAssistant.Agents.Engineering.SoftwareEngineerContracts.Parse(ScriptedChat.AppReply).Files[0];
        Assert.Equal(expectedLast.Content, files[0].Content);
        Assert.Equal(expectedFirst.Content, files[1].Content);
        var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(w => w.RunId == runId).ToListAsync(Token);
        var proofs = await db.EngineeringSourceProvenance.AsNoTracking().Where(p => p.RunId == runId).ToListAsync(Token);
        Assert.Equal(2, writes.Count);
        Assert.Equal(2, proofs.Count);
        var last = Assert.Single(proofs, p => p.WorkItemId == "notes-logic");
        var leases = await db.InferenceLeases.AsNoTracking().Where(l => l.ProjectId == project && l.Role == AgentRole.SoftwareEngineer).ToListAsync(Token);
        Assert.Equal(4, leases.Count);
        Assert.Equal(Sha256Hex.Of(ScriptedChat.AppReply).Value, Assert.Single(leases, l => l.Id == last.LeaseId).ResponseSha256);
        Assert.Equal(useQualified ? 4 : 0, transport.Bodies.Count);
        Assert.Equal(useQualified ? 0 : 4, host.Chat.EngineerCalls);
        var events = await db.EngineeringRunEvents.AsNoTracking().Where(e => e.RunId == runId).ToListAsync(Token);
        Assert.Single(events, e => e.Kind == "EngineerAtlasInspected");
        Assert.Single(events, e => e.Kind == "EngineerOutputRejected");
        Assert.Equal(native ? 1 : 0, events.Count(e => e.Kind == EngineeringRunState.NativeAtlasAdmitted));
        Assert.Equal(native ? 1 : 0, events.Count(e => e.Kind == EngineeringRunState.NativeAtlasCompleted));
        if (useQualified)
        {
            Assert.Equal(2, leases.Count(l => l.ResponseSha256 is not null));
            Assert.All(writes, write => Assert.Contains(proofs, proof => proof.LeaseId == write.LeaseId));
            for (var i = 0; i < transport.Bodies.Count; i++)
            {
                using var body = JsonDocument.Parse(transport.Bodies[i]);
                Assert.Equal(streaming, body.RootElement.GetProperty("stream").GetBoolean());
                Assert.Equal(!native, body.RootElement.TryGetProperty("format", out _));
                Assert.Equal(native && i != 0, body.RootElement.TryGetProperty("tools", out _));
            }

            using var continuation = JsonDocument.Parse(transport.Bodies[2]);
            var history = continuation.RootElement.GetProperty("messages");
            var final = history[history.GetArrayLength() - 1];
            Assert.Equal(native ? "tool" : "user", final.GetProperty("role").GetString());
            if (native)
            {
                Assert.Equal("atlas_find_symbols", final.GetProperty("tool_name").GetString());
            }
            else
            {
                Assert.StartsWith("HOST CODE ATLAS READ-ONLY RESULT", final.GetProperty("content").GetString(), StringComparison.Ordinal);
            }
        }

        var activity = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == project).ToListAsync(Token);
        Assert.All(activity, e => Assert.DoesNotContain("private-canary", e.PayloadJson, StringComparison.Ordinal));
        Assert.DoesNotContain(events, e => e.Detail.Contains("private-canary", StringComparison.Ordinal));
        if (workspace && useQualified)
        {
            var observations = activity.Where(e => e.Kind == "ObservatoryInvocationObserved").Select(e =>
                JsonSerializer.Deserialize<JsonElement>(e.PayloadJson)).ToArray();
            Assert.Equal(4, observations.Count(e => e.GetProperty("stage").GetString() == "ProviderObserved"));
            Assert.Equal(2, observations.Count(e => e.GetProperty("stage").GetString() == "CandidateAccepted"));
            Assert.Single(observations, e => e.GetProperty("stage").GetString() == "ConsultationAppended");
            var provider = observations.Where(e => e.GetProperty("stage").GetString() == "ProviderObserved").ToArray();
            Assert.All(provider, row =>
            {
                Assert.True(row.GetProperty("qualifiedProtocol").GetBoolean());
                Assert.Equal(streaming, row.GetProperty("provider").GetProperty("wire").GetProperty("streaming").GetBoolean());
                Assert.Contains(leases, lease => lease.Id == row.GetProperty("leaseId").GetString());
            });
            Assert.Equal(native ? 1 : 0, provider.Count(e =>
                e.GetProperty("provider").GetProperty("outcome").GetString() == "NativeToolReturned"));
            Assert.Equal(4, host.Services.GetRequiredService<LiveInferenceSnapshots>().Read(project).Count);
        }
        else if (!workspace)
        {
            Assert.DoesNotContain(activity, e => e.Kind == "ObservatoryInvocationObserved");
            Assert.Null(host.Services.GetService<LiveInferenceSnapshots>());
        }
    }

    [Theory]
    [InlineData("no-evidence")]
    [InlineData("version")]
    [InlineData("terminal")]
    public async Task Missing_qualification_or_terminal_failure_never_falls_back_or_commits(string scenario)
    {
        using var transport = new FixtureTransport(true, Answer("{}"), Answer("{}"), Answer("{}"));
        using var host = FixtureHost(true, true, false, transport, scenario != "no-evidence",
            scenario == "version" ? "0.99.1" : "0.99.0");
        var (project, runId) = await RunAsync(host);
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var run = await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, Token);
        Assert.Equal(EngineeringRunStatus.Failed, run.Status);
        Assert.Empty(await db.EngineeringSourceWrites.Where(w => w.RunId == runId).ToListAsync(Token));
        Assert.Empty(await db.EngineeringSourceProvenance.Where(p => p.RunId == runId).ToListAsync(Token));
        Assert.Empty(await db.EngineeringRunFiles.Where(f => f.RunId == runId).ToListAsync(Token));
        Assert.Equal(0, host.Chat.EngineerCalls);
        Assert.Equal(scenario == "terminal" ? 3 : 0, transport.Bodies.Count);
        Assert.Empty(await db.InferenceLeases.Where(l => l.ProjectId == project &&
            l.Role == AgentRole.SoftwareEngineer && l.ResponseSha256 != null).ToListAsync(Token));
    }

    [Fact]
    public async Task Live_endpoint_is_authenticated_project_scoped_and_no_store()
    {
        using var host = new TestHost { ObservatoryEnabled = true };
        var first = await host.SeedProjectAsync("Live A");
        var second = await host.SeedProjectAsync("Live B");
        var snapshots = host.Services.GetRequiredService<LiveInferenceSnapshots>();
        using var round = snapshots.Begin(new LiveRoundIdentity(first.Id, HexId.New(), HexId.New(), HexId.New(),
            "notes-page", 1, true))!;
        var path = "/api/projects/" + first.Id.Value + "/observatory/live-rounds";
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path, Token)).StatusCode);
        using var client = host.CreateAuthenticatedClient();
        using var response = await client.GetAsync(path, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.Equal(first.Id.Value, Assert.Single(body.GetProperty("rounds").EnumerateArray()).GetProperty("projectId").GetString());
        var other = await client.GetFromJsonAsync<JsonElement>("/api/projects/" + second.Id.Value + "/observatory/live-rounds", Token);
        Assert.Empty(other.GetProperty("rounds").EnumerateArray());
        using var disabled = new TestHost();
        using var disabledClient = disabled.CreateAuthenticatedClient();
        Assert.Equal(HttpStatusCode.NotFound, (await disabledClient.GetAsync(path, Token)).StatusCode);
    }

    [Fact]
    public void Production_switches_remain_closed_until_integrated_qualification_and_activation()
    {
        var options = new CodingAssistantOptions { OwnerToken = TestHost.OwnerToken };
        Assert.Empty(options.Validate());
        foreach (var (streaming, native) in new[] { (true, false), (false, true), (true, true) })
        {
            options.InitialEngineerStreamingEnabled = streaming;
            options.InitialEngineerNativeAtlasEnabled = native;
            Assert.Contains(options.Validate(), problem => problem.Contains("not yet qualified", StringComparison.Ordinal));
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddCodingAssistant(options));
        }
    }

    private static TestHost FixtureHost(bool streaming, bool native, bool workspace, FixtureTransport transport,
        bool evidence = true, string version = "0.99.0", bool protectedCapture = false, bool normalLogging = false,
        ProtectedCaptureTestDiagnostics? captureDiagnostics = null) => new()
        {
            ObservatoryEnabled = workspace,
            ProtectedCaptureEnabled = protectedCapture,
            QualificationNormalLogging = normalLogging,
            QualificationServices = services =>
            {
                captureDiagnostics?.Install(services);
                services.AddInitialEngineerProtocolPersistence();
                services.AddInitialEngineerNativeAtlas();
                services.AddInitialEngineerProtocol();
                services.AddSingleton(new OllamaEngineerRoundTransport(transport));
                services.AddSingleton<ILocalOllamaVersion>(new FixtureVersion(version));
                services.AddSingleton<IEngineerProtocolAdmission>(provider => new EngineerProtocolAdmission(
                    streaming, native, true, evidence && (streaming || native) ? [new EngineerProtocolQualification(Model,
                    Sha256Hex.Of("digest:" + Model).Value, "0.99.0", streaming, native,
                    EngineerProtocolQualification.CurrentContractRevision, Sha256Hex.Of("synthetic fixture only").Value)] : [],
                    provider.GetRequiredService<IModelCatalog>(), provider.GetRequiredService<ILocalOllamaVersion>()));
            },
        };

    [Fact]
    public async Task Paired_combined_mode_workloads_measure_observation_overhead()
    {
        if (Environment.GetEnvironmentVariable("CA_AO3_PAIRED") != "1")
        {
            Assert.Skip("Explicit owner-local AO3 paired model-free qualification only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var report = Environment.GetEnvironmentVariable("CA_AO3_PAIRED_REPORT") ??
            throw new InvalidOperationException("Missing AO3 paired report path.");
        var off = new List<double>();
        var on = new List<double>();
        var counts = new List<int>();
        string? fingerprint = null;
        int? expectedCount = null;

        async Task<double> Measure(bool enabled, bool record)
        {
            using var transport = new FixtureTransport(true, Answer(ScriptedChat.Implementation),
                NativeTool, Answer("private-canary invalid response"), Answer(ScriptedChat.AppReply));
            using var host = FixtureHost(true, true, enabled, transport, normalLogging: true);
            host.Chat.PlanReply = ScriptedChat.TwoTaskPlan;
            long started = 0;
            var (project, runId) = await RunAsync(host, _ =>
            {
                started = System.Diagnostics.Stopwatch.GetTimestamp();
                return Task.CompletedTask;
            });
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
            var run = await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, Token);
            Assert.Equal(EngineeringRunStatus.Generated, run.Status);
            Assert.Equal("SourceOnlyGenerated", run.Phase);
            Assert.Equal(4, transport.Bodies.Count);
            Assert.Equal(0, host.Chat.EngineerCalls);
            var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(w => w.RunId == runId)
                .OrderBy(w => w.Sequence).ToListAsync(Token);
            Assert.Equal(2, writes.Count);
            Assert.Equal(2, await db.EngineeringSourceProvenance.CountAsync(p => p.RunId == runId, Token));
            fingerprint ??= writes[^1].AfterSourceSha256;
            Assert.Equal(fingerprint, writes[^1].AfterSourceSha256);
            var observed = await db.ActivityEvents.AsNoTracking().CountAsync(e =>
                e.ProjectId == project && e.Kind == "ObservatoryInvocationObserved", Token);
            if (enabled)
            {
                Assert.True(observed > 0);
                expectedCount ??= observed;
                Assert.Equal(expectedCount.Value, observed);
                if (record)
                {
                    counts.Add(observed);
                }
            }
            else
            {
                Assert.Equal(0, observed);
            }

            Assert.Equal(0, await db.ObservatoryCaptures.CountAsync(c => c.ProjectId == project, Token));
            return elapsed;
        }

        _ = await Measure(false, false);
        _ = await Measure(true, false);
        for (var i = 0; i < 5; i++)
        {
            foreach (var enabled in i % 2 == 0 ? new[] { false, true } : new[] { true, false })
            {
                (enabled ? on : off).Add(await Measure(enabled, true));
            }
        }

        var offMedian = off.Order().ElementAt(2);
        var onMedian = on.Order().ElementAt(2);
        var allowed = Math.Max(100, offMedian * .05);
        var added = onMedian - offMedian;
        var passed = added <= allowed;
        await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
        {
            passed,
            classification = "AO3_MODEL_FREE_COMBINED_PAIRED_OPERATIONAL",
            logging = "NORMAL_HOST_INFORMATION_NO_TEST_TRACE_CAPTURE",
            pairs = 5,
            roundsPerRun = 4,
            setupExcluded = true,
            browserConnected = false,
            equivalentSourceFingerprint = true,
            offSamplesMs = off,
            onSamplesMs = on,
            offMedianMs = offMedian,
            onMedianMs = onMedian,
            addedMs = added,
            allowedMs = allowed,
            observationCounts = counts,
        }, new JsonSerializerOptions { WriteIndented = true }), Token);
        Assert.True(passed, "AO3 combined-mode observation exceeded the unchanged median overhead budget.");
    }

    private static async Task<(ProjectId Project, string RunId)> RunAsync(TestHost host,
        Func<ProjectId, Task>? beforeStart = null)
    {
        var (client, url, version, sha) = await ApprovedAsync(host);
        using var authenticated = client;
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var plan = await PlanAsync(client, url, version, sha);
        var project = ProjectId.Parse(url.Split('/')[^1]);
        if (beforeStart is not null)
        {
            await beforeStart(project);
        }

        using var started = await client.PostAsJsonAsync(url + "/engineering-runs", new
        {
            planRevision = 1,
            planSha256 = plan.GetProperty("planSha256").GetString(),
        }, Token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("run").GetProperty("id").GetString()!;
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var run = await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, Token);
        await host.Services.GetRequiredService<IJobQueue>().WaitAsync(run.JobId!.Value, Token).WaitAsync(TestLimits.Stuck, Token);
        return (project, runId);
    }

    private static string Answer(string text) => JsonSerializer.Serialize(new
    {
        done = true,
        done_reason = "stop",
        message = new { role = "assistant", content = text },
    });

    private sealed class FixtureTransport(bool streaming, params string[] replies) : HttpMessageHandler
    {
        private readonly Queue<string> _replies = new(replies);
        internal List<string> Bodies { get; } = [];
        internal Func<int, CancellationToken, Task>? DuringRead { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(new Uri("http://127.0.0.1:11434/api/chat"), request.RequestUri);
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            var body = _replies.Dequeue();
            if (DuringRead is { } callback)
            {
                var round = Bodies.Count;
                var content = new StreamContent(new CallbackStream(Encoding.UTF8.GetBytes(body),
                    cancellation => callback(round, cancellation)));
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(streaming ? "application/x-ndjson" : "application/json");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, streaming ? "application/x-ndjson" : "application/json"),
            };
        }
    }

    private sealed class CallbackStream(byte[] bytes, Func<CancellationToken, Task> callback) : MemoryStream(bytes)
    {
        private readonly int _firstReadLength = FirstReadLength(bytes);
        private int _reads;

        private static int FirstReadLength(byte[] payload)
        {
            var newline = Array.IndexOf(payload, (byte)'\n');
            return newline < 0 ? Math.Max(1, payload.Length / 2) : newline + 1;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (++_reads == 1)
            {
                return await base.ReadAsync(buffer[..Math.Min(buffer.Length, _firstReadLength)], cancellationToken);
            }

            if (_reads == 2)
            {
                await callback(cancellationToken);
            }

            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class FixtureVersion(string version) : ILocalOllamaVersion
    {
        public Task<string?> ReadAsync(CancellationToken cancellation) => Task.FromResult<string?>(version);
    }
}
