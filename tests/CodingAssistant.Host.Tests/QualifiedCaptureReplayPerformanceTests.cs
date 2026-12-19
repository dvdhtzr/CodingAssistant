using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodingAssistant.Agents;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>Owner-local synthetic-project experiment. One live response acquisition, then exact
/// bounded in-memory replay in disposable hosts. No replay is real inference or release evidence.</summary>
public sealed class QualifiedCaptureReplayPerformanceTests
{
    private const string Model = "qwen3.5:9b";
    private const string Digest = "56671c2ab9385f9cfcb404638e32cd62d88e3501d44822208363c010179a3c90";
    private const string Version = "0.40.18";
    private const int MaximumRounds = 5;
    private const int MaximumWireBytes = 2 * 1024 * 1024;

    [Fact]
    public async Task Measure_protected_capture_with_identical_real_provider_wire()
    {
        if (Environment.GetEnvironmentVariable("CA_AO3_CONTROLLED_PERF") != "1")
        {
            Assert.Skip("Explicit owner-local disposable controlled performance experiment only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var report = Environment.GetEnvironmentVariable("CA_AO3_CONTROLLED_REPORT") ??
            throw new InvalidOperationException("Missing controlled performance report path.");
        var commit = Environment.GetEnvironmentVariable("CA_AO3_COMMIT") ?? "";
        Assert.True(commit.Length == 40 && Sha256Hex.IsValid(commit.PadRight(64, '0')));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(20));
        var token = deadline.Token;
        var catalog = new OllamaModelCatalog();
        var transcript = new List<RecordedRound>();
        var off = new List<Sample>();
        var on = new List<Sample>();
        var facts = new Dictionary<string, object?>
        {
            ["passed"] = false,
            ["classification"] = "AO3_ACTUAL_WIRE_CONTROLLED_REPLAY",
            ["commit"] = commit,
            ["model"] = Model,
            ["digest"] = Digest,
            ["serverVersion"] = Version,
            ["stage"] = "Inventory",
            ["productionActivation"] = false,
            ["executionEnabled"] = false,
            ["actualPairedLivePerformanceEstablished"] = false,
            ["rawWirePersisted"] = false,
            ["replayIsLiveInference"] = false,
            ["acquisitionBuffersWireBeforeParser"] = true,
            ["pairs"] = 5,
            ["temperature"] = 0.2,
            ["numCtx"] = 16384,
            ["numPredict"] = 8000,
            ["thinking"] = false,
            ["operationalSamples"] = off,
            ["fullProtocolSamples"] = on,
        };
        try
        {
            Assert.Equal(Digest, await catalog.DigestAsync(Model, token));
            Assert.Equal(Version, await catalog.ReadAsync(token));
            Assert.Contains(Model, await catalog.ListAsync(token));
            facts["stage"] = "OneActualAcquisition";
            // Only the disposable synthetic project has explicit FullProtocol consent.
            // The test-only HTTP handler holds at most five bounded responses in memory.
            var acquired = await RunAsync(catalog, commit, transcript, true, true, token);
            facts["acquisition"] = acquired;
            facts["recordedRounds"] = transcript.Count;
            Assert.InRange(transcript.Count, 1, MaximumRounds);
            Assert.Equal(transcript.Count, acquired.Rounds);
            Assert.Equal(5 * acquired.Rounds, acquired.Captures);
            Assert.Equal(0, acquired.NativeCalls);
            Assert.True(acquired.State is "Generated" or "Failed");
            Assert.True(acquired.State == "Generated" || acquired.ModelRejected);
            Assert.True(acquired.ProviderMs > 0 && acquired.ProviderExcludingLoadMs > 0);
            facts["stage"] = "WarmReplay";
            Match(acquired, await RunAsync(catalog, commit, transcript, false, false, token), false);
            Match(acquired, await RunAsync(catalog, commit, transcript, false, true, token), true);
            facts["stage"] = "PairedReplay";
            for (var pair = 0; pair < 5; pair++)
            {
                foreach (var full in pair % 2 == 0 ? new[] { false, true } : new[] { true, false })
                {
                    var sample = await RunAsync(catalog, commit, transcript, false, full, token);
                    (full ? on : off).Add(sample);
                    Match(acquired, sample, full);
                }
            }

            var baseline = off.Select(s => s.WallMs).Order().ElementAt(2);
            var enabled = on.Select(s => s.WallMs).Order().ElementAt(2);
            var added = enabled - baseline;
            // This is a modeled end-to-end percentage, NOT a measured paired live elapsed percentage.
            var estimatedPercent = 100 * added / (baseline + acquired.ProviderExcludingLoadMs);
            facts["operationalMedianMs"] = baseline;
            facts["fullProtocolMedianMs"] = enabled;
            facts["addedReplayMs"] = added;
            facts["estimatedProviderNormalizedAddedPercent"] = estimatedPercent;
            facts["estimatedWithinTenPercent"] = estimatedPercent <= 10;
            facts["stage"] = "Complete";
            facts["passed"] = true;
        }
        finally
        {
            foreach (var round in transcript)
            {
                CryptographicOperations.ZeroMemory(round.Wire);
            }

            await File.WriteAllTextAsync(report, JsonSerializer.Serialize(facts,
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }), CancellationToken.None);
        }
    }

    private static void Match(Sample acquired, Sample replay, bool full)
    {
        Assert.Equal(acquired.State, replay.State);
        Assert.Equal(acquired.ModelRejected, replay.ModelRejected);
        Assert.Equal(acquired.Rounds, replay.Rounds);
        Assert.Equal(acquired.Writes, replay.Writes);
        Assert.Equal(acquired.Proofs, replay.Proofs);
        Assert.Equal(acquired.SourceFingerprint, replay.SourceFingerprint);
        Assert.Equal(acquired.Rejections, replay.Rejections);
        Assert.Equal(0, replay.NativeCalls);
        Assert.Equal(acquired.ProviderMs, replay.ProviderMs);
        Assert.Equal(acquired.ProviderExcludingLoadMs, replay.ProviderExcludingLoadMs);
        Assert.Equal(full ? acquired.Captures : 0, replay.Captures);
        Assert.Equal(full ? acquired.VisibleAnswers : 0, replay.VisibleAnswers);
    }

    private static async Task<Sample> RunAsync(OllamaModelCatalog catalog, string commit, List<RecordedRound> transcript,
        bool acquire, bool full, CancellationToken token)
    {
        using var wire = new ReplayHandler(transcript, acquire);
        var qualification = new EngineerProtocolQualification(Model, Digest, Version, true, true,
            EngineerProtocolQualification.CurrentContractRevision, Sha256Hex.Of("disposable controlled performance:" + commit).Value);
        using var host = new TestHost
        {
            ObservatoryEnabled = true,
            ProtectedCaptureEnabled = true,
            QualificationNormalLogging = true,
            QualificationServices = services =>
            {
                services.AddInitialEngineerProtocolPersistence();
                services.AddInitialEngineerNativeAtlas();
                services.AddInitialEngineerProtocol();
                services.AddSingleton(new OllamaEngineerRoundTransport(wire));
                services.AddSingleton<IModelCatalog>(catalog);
                services.AddSingleton<ILocalOllamaVersion>(catalog);
                services.AddSingleton<IEngineerProtocolAdmission>(new EngineerProtocolAdmission(true, true, true,
                    [qualification], catalog, catalog));
            },
        };
        // Existing validated plan; no embedded source or experimental plan schema.
        host.Chat.PlanReply = ScriptedChat.Plan;
        using var configured = host.WithWebHostBuilder(builder =>
        {
            foreach (var role in new[] { "Interview", "Coder", "Reviewer", "Qa" })
            {
                builder.UseSetting("CodingAssistant:Models:" + role, Model);
            }
        });
        using var client = configured.CreateClient();
        client.BaseAddress = new Uri("http://127.0.0.1:12345");
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestHost.OwnerToken);
        var status = await client.GetFromJsonAsync<JsonElement>("/api/status", token);
        Assert.False(status.GetProperty("executionEnabled").GetBoolean());
        using var created = await client.PostAsJsonAsync("/api/projects", new
        {
            requestId = HexId.New(),
            title = "AO3 disposable notes fixture",
            objective = "Create a small offline notes page. Use only HTML and JavaScript.",
        }, token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var project = ProjectId.Parse((await created.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("id").GetString()!);
        var url = "/api/projects/" + project.Value;
        await Json(await client.PostAsJsonAsync(url + "/interview/turns", new { expectedSequence = 0, model = Model }, token));
        await Json(await client.PostAsJsonAsync(url + "/interview/turns",
            new { expectedSequence = 1, message = "Just me, on my laptop." }, token));
        var spec = (await Json(await client.PostAsJsonAsync(url + "/interview/specifications", new { expectedSequence = 3 }, token)))
            .GetProperty("specification");
        var specVersion = spec.GetProperty("version").GetInt32();
        var sha = spec.GetProperty("sha256").GetString()!;
        await Json(await client.PostAsJsonAsync(url + "/interview/approval", new { version = specVersion, sha256 = sha }, token));
        var stack = await RecommendAndApproveAsync(client, url, specVersion, sha, "technology-stack");
        var architecture = await RecommendAndApproveAsync(client, url, specVersion, sha, "architecture-style");
        var plan = await PlanAsync(client, url, specVersion, sha);
        var planHash = plan.GetProperty("planSha256").GetString()!;
        wire.Bind(planHash, plan.GetProperty("architectureSha256").GetString()!,
            stack.GetProperty("proposalSha256").GetString()!, architecture.GetProperty("proposalSha256").GetString()!);
        using var roleResult = await client.PutAsJsonAsync(url + "/agent-models/SoftwareEngineer", new { model = Model }, token);
        roleResult.EnsureSuccessStatusCode();
        if (full)
        {
            await InfrastructureServices.InitializeObservatoryKeyAsync(host.DataDirectory, token);
            var store = configured.Services.GetRequiredService<EfObservatoryCaptureStore>();
            var initial = await store.ReadPolicyAsync(project, token);
            await store.ChangePolicyAsync(project, initial.Revision, RecordingLevel.FullProtocol,
                initial.ConfirmationFor(RecordingLevel.FullProtocol), true, token);
        }

        var timer = Stopwatch.GetTimestamp();
        using var started = await client.PostAsJsonAsync(url + "/engineering-runs",
            new { planRevision = 1, planSha256 = planHash }, token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("run").GetProperty("id").GetString()!;
        var contexts = configured.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(token);
        var job = (await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, token)).JobId!.Value;
        await configured.Services.GetRequiredService<IJobQueue>().WaitAsync(job, token);
        var elapsed = Stopwatch.GetElapsedTime(timer).TotalMilliseconds;
        Assert.True(wire.MatchedAll);
        Assert.Equal(0, host.Chat.EngineerCalls);
        var run = await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, token);
        var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(w => w.RunId == runId).OrderBy(w => w.Sequence).ToListAsync(token);
        var proofs = await db.EngineeringSourceProvenance.CountAsync(p => p.RunId == runId, token);
        Assert.Equal(writes.Count, proofs);
        var events = await db.EngineeringRunEvents.AsNoTracking().Where(e => e.RunId == runId).ToListAsync(token);
        var activity = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == project &&
            e.Kind == "ObservatoryInvocationObserved").OrderBy(e => e.Sequence).ToListAsync(token);
        var observations = activity.Select(e => JsonSerializer.Deserialize<JsonElement>(e.PayloadJson)).ToArray();
        var providers = observations.Where(e => e.GetProperty("stage").GetString() == "ProviderObserved")
            .Select(e => e.GetProperty("provider")).ToArray();
        Assert.Equal(transcript.Count, providers.Length);
        Assert.All(providers, p =>
        {
            Assert.Equal("AnswerReturned", p.GetProperty("outcome").GetString());
            Assert.True(p.GetProperty("wire").GetProperty("streaming").GetBoolean());
        });
        var providerMs = providers.Sum(p => p.GetProperty("completion").GetProperty("totalDuration").GetInt64() / 1_000_000.0);
        var loadMs = providers.Sum(p => p.GetProperty("completion").GetProperty("loadDuration").GetInt64() / 1_000_000.0);
        Assert.InRange(loadMs, 0, providerMs);
        var rejected = observations.Any(e => e.GetProperty("stage").GetString() == "InvocationStopped" &&
            e.GetProperty("decision").GetProperty("code").GetString() == "MODEL_OUTPUT_REJECTED");
        var captures = await db.ObservatoryCaptures.AsNoTracking().Where(c => c.ProjectId == project).ToListAsync(token);
        Assert.Equal(captures.Count, await db.ObservatoryCaptureMetadata.CountAsync(c => c.ProjectId == project, token));
        client.DefaultRequestHeaders.Add("Origin", "http://127.0.0.1:12345");
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
        client.DefaultRequestHeaders.Add("X-CodingAssistant-Client", "observatory-recording");
        var visibleAnswers = 0;
        foreach (var capture in captures)
        {
            using var response = await client.GetAsync(url + "/observatory/invocations/" + capture.InvocationId +
                "/captures/" + capture.Id + "?revision=1", token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var body = (await response.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("content");
            if (capture.Classification == CaptureClassification.Response && body.TryGetProperty("segments", out _))
            {
                visibleAnswers++;
            }
        }
        Assert.Equal(Digest, await catalog.DigestAsync(Model, token));
        Assert.Equal(Version, await catalog.ReadAsync(token));
        return new Sample(elapsed, providerMs, providerMs - loadMs, run.Status.ToString(), rejected, providers.Length, writes.Count, proofs,
            writes.LastOrDefault()?.AfterSourceSha256, events.Count(e => e.Kind == "EngineerOutputRejected"),
            events.Count(e => e.Kind == EngineeringRunState.NativeAtlasCompleted), captures.Count, visibleAnswers);
    }

    private sealed record Sample(double WallMs, double ProviderMs, double ProviderExcludingLoadMs, string State, bool ModelRejected, int Rounds,
        int Writes, int Proofs, string? SourceFingerprint, int Rejections, int NativeCalls, int Captures, int VisibleAnswers);

    private sealed record RecordedRound(string RequestFingerprint, byte[] Wire);

    /// <summary>Test-only bounded HTTP seam. Never persists request or response bodies.
    /// Replays reject every mismatch except explicitly bound synthetic project-specific approval hashes.</summary>
    private sealed class ReplayHandler(List<RecordedRound> transcript, bool acquire) : HttpMessageHandler
    {
        private string[] _hashes = [];
        private int _index;
        public bool MatchedAll => _index == transcript.Count;

        public void Bind(params string[] hashes)
        {
            Assert.Equal(4, hashes.Length);
            Assert.All(hashes, hash => Assert.True(Sha256Hex.IsValid(hash)));
            _hashes = hashes;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(new Uri("http://127.0.0.1:11434/api/chat"), request.RequestUri);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.InRange(_index, 0, MaximumRounds - 1);
            Assert.Equal(4, _hashes.Length);
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var normalized = body;
            for (var i = 0; i < _hashes.Length; i++)
            {
                normalized = normalized.Replace(_hashes[i], "FIXTURE_APPROVAL_" + i, StringComparison.Ordinal);
            }

            var fingerprint = Sha256Hex.Of(normalized).Value;
            byte[] bytes;
            if (acquire)
            {
                using var client = new HttpClient(new HttpClientHandler
                {
                    UseProxy = false,
                    AllowAutoRedirect = false,
                    UseCookies = false,
                })
                {
                    Timeout = Timeout.InfiniteTimeSpan,
                };
                using var outbound = new HttpRequestMessage(HttpMethod.Post, request.RequestUri)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
                using var response = await client.SendAsync(outbound, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                var buffer = new byte[MaximumWireBytes + 1];
                try
                {
                    var length = 0;
                    int count;
                    while ((count = await stream.ReadAsync(buffer.AsMemory(length,
                        Math.Min(4096, buffer.Length - length)), cancellationToken)) != 0)
                    {
                        length += count;
                        Assert.True(length <= MaximumWireBytes, "Synthetic fixture wire exceeded the bound.");
                    }

                    bytes = buffer.AsSpan(0, length).ToArray();
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(buffer);
                }

                transcript.Add(new RecordedRound(fingerprint, bytes));
            }
            else
            {
                Assert.True(_index < transcript.Count, "Replay requested an unrecorded round.");
                var recorded = transcript[_index];
                Assert.True(recorded.RequestFingerprint == fingerprint, "Replay request fingerprint mismatch.");
                bytes = recorded.Wire;
            }

            _index++;
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-ndjson");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }
}
