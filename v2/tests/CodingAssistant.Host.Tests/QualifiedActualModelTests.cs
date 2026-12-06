using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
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

/// <summary>Explicit disposable qualification, not a production allowlist. Real SE transport only.</summary>
public sealed class QualifiedActualModelTests
{
    [Fact]
    public async Task Selected_installed_model_completes_qualified_source_and_native_consultation()
    {
        if (Environment.GetEnvironmentVariable("CA_AO3_ACTUAL") != "1")
        {
            Assert.Skip("Explicit owner-local actual model qualification only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var model = Environment.GetEnvironmentVariable("CA_AO3_MODEL") ?? "";
        var mode = Environment.GetEnvironmentVariable("CA_AO3_MODE") ?? "";
        var report = Environment.GetEnvironmentVariable("CA_AO3_REPORT") ?? "";
        var commit = Environment.GetEnvironmentVariable("CA_AO3_COMMIT") ?? "";
        Assert.True(ModelName.IsValidLocal(model) && Sha256Hex.IsValid(commit.PadRight(64, '0')) && commit.Length == 40);
        Assert.True(mode is "Combined" or "Streaming" or "Native");
        Assert.False(string.IsNullOrWhiteSpace(report));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(45));
        var token = deadline.Token;
        var performanceLevel = Environment.GetEnvironmentVariable("CA_AO3_PERF_LEVEL");
        Assert.True(performanceLevel is null or "Operational" or "FullProtocol");
        Assert.True(performanceLevel is null || mode == "Combined");
        var protectedRecording = performanceLevel != "Operational";
        var streaming = mode != "Native";
        var native = mode != "Streaming";
        var catalog = new OllamaModelCatalog();
        var digest = await catalog.DigestAsync(model, token);
        var version = await catalog.ReadAsync(token);
        var facts = new Dictionary<string, object?>
        {
            ["passed"] = false,
            ["classification"] = "AO3_DISPOSABLE_ACTUAL_MODEL_PROBE",
            ["commit"] = commit,
            ["model"] = model,
            ["digest"] = digest,
            ["serverVersion"] = version,
            ["mode"] = mode,
            ["stage"] = "Inventory",
            ["performanceLevel"] = performanceLevel,
            ["workload"] = performanceLevel is null ? "NativeConsultationQualification" : "FixedSingleTaskEngineeringPerformance",
            ["browserConnected"] = false,
            ["contractRevision"] = EngineerProtocolQualification.CurrentContractRevision,
            ["temperature"] = 0.2,
            ["numCtx"] = 16384,
            ["numPredict"] = 8000,
            ["thinking"] = false,
            ["productionActivation"] = false,
            ["executionEnabled"] = false,
        };
        try
        {
            Assert.True(Sha256Hex.IsValid(digest) && EngineerProtocolQualification.IsVersion(version),
                "Exact local installed model and server version are required.");
            Assert.Contains(model, await catalog.ListAsync(token));
            var qualification = new EngineerProtocolQualification(model, digest!, version!, streaming, native,
                EngineerProtocolQualification.CurrentContractRevision, Sha256Hex.Of("disposable actual probe only:" + commit).Value);
            facts["stage"] = "DisposableSetup";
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
                    services.AddSingleton<IModelCatalog>(catalog);
                    services.AddSingleton<ILocalOllamaVersion>(catalog);
                    services.AddSingleton<IEngineerProtocolAdmission>(new EngineerProtocolAdmission(streaming, native, true,
                        [qualification], catalog, catalog));
                },
            };
            // Scripted planning establishes an approved fixture; it never supplies SE output.
            host.Chat.PlanReply = performanceLevel is null
                ? ScriptedChat.TwoTaskPlan.Replace("Write the note script.",
                    "Inspect the saved page using one permitted read-only Atlas lookup before writing the note script. Search for a notes symbol or page element. Use the actual returned evidence, then produce the complete changeset.",
                    StringComparison.Ordinal)
                : JsonSerializer.Serialize(new
                {
                    summary = "Create a fixed small notes page for a disposable performance measurement.",
                    tasks = new[]
                    {
                        new
                        {
                            id = "notes-page",
                            title = "Notes page",
                            description = "For this fixed-output benchmark, emit the following complete JSON changeset exactly, without Markdown. Do not add files or change content: " + ScriptedChat.Implementation,
                            dependsOn = Array.Empty<string>(),
                            acceptanceCriteria = new[] { "The fixed index.html exists with the supplied content" },
                        },
                    },
                    testStrategy = new[] { "Inspect the saved index.html only; do not execute generated source" },
                    risks = Array.Empty<string>(),
                });
            using var configured = host.WithWebHostBuilder(builder =>
            {
                foreach (var role in new[] { "Interview", "Coder", "Reviewer", "Qa" })
                {
                    builder.UseSetting("CodingAssistant:Models:" + role, model);
                }
            });
            using var client = configured.CreateClient();
            client.BaseAddress = new Uri("http://127.0.0.1:12345");
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestHost.OwnerToken);
            client.DefaultRequestHeaders.Add("Origin", "http://127.0.0.1:12345");
            client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
            client.DefaultRequestHeaders.Add("X-CodingAssistant-Client", "observatory-recording");
            var status = await client.GetFromJsonAsync<JsonElement>("/api/status", token);
            Assert.False(status.GetProperty("executionEnabled").GetBoolean());
            using var created = await client.PostAsJsonAsync("/api/projects", new
            {
                requestId = HexId.New(),
                title = "AO3 disposable notes fixture",
                objective = performanceLevel is null
                    ? "Create a small offline notes page and its note script. Use only HTML and JavaScript."
                    : "Create the specified fixed offline notes page in index.html only. Follow the approved exact changeset for the benchmark.",
            }, token);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var project = ProjectId.Parse((await created.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("id").GetString()!);
            var url = "/api/projects/" + project.Value;
            using var turn = await client.PostAsJsonAsync(url + "/interview/turns", new { expectedSequence = 0, model }, token);
            turn.EnsureSuccessStatusCode();
            using var next = await client.PostAsJsonAsync(url + "/interview/turns",
                new { expectedSequence = 1, message = "Just me, on my laptop." }, token);
            next.EnsureSuccessStatusCode();
            using var draft = await client.PostAsJsonAsync(url + "/interview/specifications", new { expectedSequence = 3 }, token);
            draft.EnsureSuccessStatusCode();
            var spec = (await draft.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("specification");
            var specVersion = spec.GetProperty("version").GetInt32();
            var sha = spec.GetProperty("sha256").GetString()!;
            using var approved = await client.PostAsJsonAsync(url + "/interview/approval", new { version = specVersion, sha256 = sha }, token);
            approved.EnsureSuccessStatusCode();
            await RecommendAndApproveAsync(client, url, specVersion, sha, "technology-stack");
            await RecommendAndApproveAsync(client, url, specVersion, sha, "architecture-style");
            var plan = await PlanAsync(client, url, specVersion, sha);
            using var role = await client.PutAsJsonAsync(url + "/agent-models/SoftwareEngineer", new { model }, token);
            role.EnsureSuccessStatusCode();
            if (protectedRecording)
            {
                await InfrastructureServices.InitializeObservatoryKeyAsync(host.DataDirectory, token);
                var store = configured.Services.GetRequiredService<EfObservatoryCaptureStore>();
                var initial = await store.ReadPolicyAsync(project, token);
                using var consent = await client.PutAsJsonAsync(url + "/observatory/recording", new
                {
                    expectedRevision = initial.Revision,
                    level = "FullProtocol",
                    confirmation = initial.ConfirmationFor(RecordingLevel.FullProtocol),
                }, token);
                Assert.Equal(HttpStatusCode.OK, consent.StatusCode);
            }

            facts["stage"] = "ActualEngineering";
            var timer = Stopwatch.GetTimestamp();
            using var started = await client.PostAsJsonAsync(url + "/engineering-runs",
                new { planRevision = 1, planSha256 = plan.GetProperty("planSha256").GetString() }, token);
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("run").GetProperty("id").GetString()!;
            var contexts = configured.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await contexts.CreateDbContextAsync(token);
            var job = (await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, token)).JobId!.Value;
            var finished = configured.Services.GetRequiredService<IJobQueue>().WaitAsync(job, token);
            var liveOffsets = new Dictionary<string, long>(StringComparer.Ordinal);
            var liveUpdates = 0;
            var midstream = false;
            var readerGap = false;
            while (!finished.IsCompleted)
            {
                using var live = await client.GetAsync(url + "/observatory/live-rounds", token);
                live.EnsureSuccessStatusCode();
                var body = await live.Content.ReadFromJsonAsync<JsonElement>(token);
                foreach (var row in body.GetProperty("rounds").EnumerateArray())
                {
                    var lease = row.GetProperty("leaseId").GetString()!;
                    var offset = row.GetProperty("offset").GetInt64();
                    if (offset > liveOffsets.GetValueOrDefault(lease, -1))
                    {
                        liveUpdates++;
                        liveOffsets[lease] = offset;
                    }

                    midstream |= row.GetProperty("state").GetString() == "Receiving" && row.GetProperty("frames").GetInt32() > 0;
                }

                // No outstanding read while the consumer goes away. Reconnect by reading latest state.
                if (!readerGap && midstream)
                {
                    readerGap = true;
                    await Task.WhenAny(finished, Task.Delay(1500, token));
                }

                await Task.WhenAny(finished, Task.Delay(250, token));
                token.ThrowIfCancellationRequested();
            }

            await finished;
            facts["wallMs"] = Stopwatch.GetElapsedTime(timer).TotalMilliseconds;
            facts["liveUpdates"] = liveUpdates;
            facts["midstreamReadback"] = midstream;
            facts["readerGap"] = readerGap;
            var run = await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, token);
            var events = await db.EngineeringRunEvents.AsNoTracking().Where(e => e.RunId == runId).ToListAsync(token);
            var leases = await db.InferenceLeases.AsNoTracking().Where(l => l.ProjectId == project && l.Role == AgentRole.SoftwareEngineer).ToListAsync(token);
            var proofs = await db.EngineeringSourceProvenance.AsNoTracking().Where(p => p.RunId == runId).ToListAsync(token);
            var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(w => w.RunId == runId).ToListAsync(token);
            var activity = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == project && e.Kind == "ObservatoryInvocationObserved").OrderBy(e => e.Sequence).ToListAsync(token);
            var observations = activity.Select(e => JsonSerializer.Deserialize<JsonElement>(e.PayloadJson)).ToArray();
            var providers = observations.Where(e => e.GetProperty("stage").GetString() == "ProviderObserved").ToArray();
            var consultations = observations.Where(e => e.GetProperty("stage").GetString() == "ConsultationAppended").ToArray();
            var nativeCompleted = events.Count(e => e.Kind == EngineeringRunState.NativeAtlasCompleted);
            facts["sourceState"] = run.Status.ToString();
            facts["sourceFingerprint"] = writes.OrderBy(w => w.Sequence).LastOrDefault()?.AfterSourceSha256;
            facts["roundCount"] = providers.Length;
            facts["sourceWrites"] = writes.Count;
            facts["sourceProofs"] = proofs.Count;
            facts["nativeCompleted"] = nativeCompleted;
            facts["consultations"] = consultations.Length;
            facts["scriptedEngineerCalls"] = host.Chat.EngineerCalls;
            // Only previously sanitized host metadata; no model text, paths, IDs or tool arguments.
            facts["providers"] = providers.Select(p => p.GetProperty("provider")).ToArray();
            facts["terminalCodes"] = observations.Where(e => e.GetProperty("stage").GetString() == "InvocationStopped")
                .Select(e => e.GetProperty("decision").GetProperty("code").GetString()).ToArray();
            facts["rejections"] = events.Count(e => e.Kind == "EngineerOutputRejected");
            var captures = await db.ObservatoryCaptures.AsNoTracking().Where(c => c.ProjectId == project).ToListAsync(token);
            facts["captures"] = captures.Count;
            var safeAnswer = false;
            var nativeCall = false;
            var continuation = false;
            var atlasResult = false;
            foreach (var capture in captures)
            {
                using var response = await client.GetAsync(url + "/observatory/invocations/" + capture.InvocationId +
                    "/captures/" + capture.Id + "?revision=1", token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                var body = (await response.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("content");
                if (capture.Classification == CaptureClassification.Response)
                {
                    safeAnswer |= body.TryGetProperty("segments", out _);
                }
                else if (capture.Classification == CaptureClassification.ProviderResponse)
                {
                    nativeCall |= body.TryGetProperty("nativeCall", out _);
                }
                else if (capture.Classification == CaptureClassification.ProviderRequest && body.TryGetProperty("messages", out var messages))
                {
                    continuation |= messages.EnumerateArray().Any(m => m.GetProperty("role").GetString() == "tool");
                }
                else if (capture.Classification == CaptureClassification.AtlasResult)
                {
                    atlasResult |= body.TryGetProperty("name", out _);
                }
            }

            facts["safeAnswerReadback"] = safeAnswer;
            facts["nativeCallReadback"] = nativeCall;
            facts["nativeContinuationReadback"] = continuation;
            facts["atlasResultReadback"] = atlasResult;
            facts["stage"] = "VerifyEvidence";
            Assert.Equal(EngineeringRunStatus.Generated, run.Status);
            Assert.Equal("SourceOnlyGenerated", run.Phase);
            var expectedWrites = performanceLevel is null ? 2 : 1;
            Assert.Equal(expectedWrites, writes.Count);
            Assert.Equal(expectedWrites, proofs.Count);
            if (performanceLevel is not null)
            {
                var expected = CodingAssistant.Agents.Engineering.SoftwareEngineerContracts.Parse(ScriptedChat.Implementation).Files[0];
                var file = Assert.Single(await db.EngineeringRunFiles.AsNoTracking().Where(f => f.RunId == runId).ToListAsync(token));
                Assert.Equal(expected.Path, file.Path);
                Assert.Equal(expected.Content, file.Content);
                Assert.Single(providers);
                Assert.Empty(consultations);
                Assert.Equal(0, nativeCompleted);
                Assert.Equal(0, events.Count(e => e.Kind == "EngineerOutputRejected"));
            }
            Assert.All(proofs, proof =>
            {
                Assert.Contains(leases, lease => lease.Id == proof.LeaseId && lease.ModelDigest == digest &&
                    lease.ResponseSha256 != null && lease.Model == model);
            });
            Assert.Equal(0, host.Chat.EngineerCalls);
            // Qualification must demonstrate a real consultation. Performance is a separate
            // measurement of a valid workload: a model may choose a direct answer in either arm.
            if (performanceLevel is null)
            {
                Assert.NotEmpty(consultations);
            }

            if (protectedRecording)
            {
                Assert.True(safeAnswer, "Protected assembled answer required.");
                if (performanceLevel is null || consultations.Length > 0)
                {
                    Assert.True(atlasResult, "Actual consultation requires protected Atlas result readback.");
                }
            }
            else
            {
                Assert.Empty(captures);
            }

            if (native)
            {
                if (performanceLevel is null)
                {
                    Assert.True(nativeCompleted > 0, "Actual model-selected native consultation required for qualification.");
                }

                Assert.Equal(nativeCompleted, events.Count(e => e.Kind == EngineeringRunState.NativeAtlasAdmitted));
                Assert.Equal(nativeCompleted, providers.Count(p =>
                    p.GetProperty("provider").GetProperty("outcome").GetString() == "NativeToolReturned"));
                Assert.Equal(nativeCompleted, consultations.Length);
                if (protectedRecording && nativeCompleted > 0)
                {
                    Assert.True(nativeCall && continuation, "Actual native call and continuation require protected readback.");
                }
            }

            if (streaming)
            {
                Assert.True(midstream, "Genuine nonterminal frames must be observable before completion.");
                Assert.Contains(providers, p => p.GetProperty("provider").TryGetProperty("wire", out var wire) &&
                    wire.GetProperty("frames").GetInt32() > 1);
            }

            Assert.Equal(digest, await catalog.DigestAsync(model, token));
            Assert.Equal(version, await catalog.ReadAsync(token));
            facts["stage"] = "Complete";
            facts["passed"] = true;
        }
        finally
        {
            await File.WriteAllTextAsync(report, JsonSerializer.Serialize(facts, new JsonSerializerOptions { WriteIndented = true }),
                CancellationToken.None);
        }
    }
}
