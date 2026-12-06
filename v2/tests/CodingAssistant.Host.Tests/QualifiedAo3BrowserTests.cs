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

/// <summary>Owner-local Combined-mode browser simulation: HTTP client exercises every Observatory
/// endpoint a browser would call during a streaming + native-tool qualification run.</summary>
public sealed class QualifiedAo3BrowserTests
{
    [Fact]
    public async Task Combined_mode_observatory_endpoints_serve_all_browser_readable_surfaces()
    {
        if (Environment.GetEnvironmentVariable("CA_AO3_BROWSER") != "1")
        {
            Assert.Skip("Explicit owner-local AO3 browser simulation qualification only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var model = Environment.GetEnvironmentVariable("CA_AO3_BROWSER_MODEL") ?? "";
        var commit = Environment.GetEnvironmentVariable("CA_AO3_COMMIT") ?? "";
        var report = Environment.GetEnvironmentVariable("CA_AO3_BROWSER_REPORT") ?? "";
        Assert.True(ModelName.IsValidLocal(model));
        Assert.True(Sha256Hex.IsValid(commit.PadRight(64, '0')) && commit.Length == 40);
        Assert.False(string.IsNullOrWhiteSpace(report));

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(45));
        var token = deadline.Token;
        var catalog = new OllamaModelCatalog();
        var digest = await catalog.DigestAsync(model, token);
        var version = await catalog.ReadAsync(token);
        var facts = new Dictionary<string, object?>
        {
            ["passed"] = false,
            ["classification"] = "AO3_OPERATIONAL_BROWSER_PASS",
            ["commit"] = commit,
            ["model"] = model,
            ["digest"] = digest,
            ["serverVersion"] = version,
            ["mode"] = "Combined",
            ["productionActivation"] = false,
            ["executionEnabled"] = false,
        };
        try
        {
            Assert.True(Sha256Hex.IsValid(digest) && EngineerProtocolQualification.IsVersion(version),
                "Exact local installed model and server version are required.");

            var qualification = new EngineerProtocolQualification(model, digest!, version!, true, true,
                EngineerProtocolQualification.CurrentContractRevision, Sha256Hex.Of("ao3-browser-probe:" + commit).Value);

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
                    services.AddSingleton<IEngineerProtocolAdmission>(new EngineerProtocolAdmission(true, true, true,
                        [qualification], catalog, catalog));
                },
            };
            host.Chat.PlanReply = ScriptedChat.TwoTaskPlan.Replace("Write the note script.",
                "Inspect the saved page using one permitted read-only Atlas lookup before writing the note script. Search for a notes symbol or page element. Use the actual returned evidence, then produce the complete changeset.",
                StringComparison.Ordinal);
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

            // Create project and go through the full approval flow using configured's client.
            using var created = await client.PostAsJsonAsync("/api/projects", new
            {
                requestId = HexId.New(),
                title = "AO3 browser simulation fixture",
                objective = "Create a small offline notes page and its note script. Use only HTML and JavaScript.",
            }, token);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var projectId = ProjectId.Parse((await created.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("id").GetString()!);
            var url = "/api/projects/" + projectId.Value;

            using var turn1 = await client.PostAsJsonAsync(url + "/interview/turns", new { expectedSequence = 0, model }, token);
            turn1.EnsureSuccessStatusCode();
            using var turn2 = await client.PostAsJsonAsync(url + "/interview/turns",
                new { expectedSequence = 1, message = "Just me, on my laptop." }, token);
            turn2.EnsureSuccessStatusCode();
            using var draft = await client.PostAsJsonAsync(url + "/interview/specifications", new { expectedSequence = 3 }, token);
            draft.EnsureSuccessStatusCode();
            var spec = (await draft.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("specification");
            var specVersion = spec.GetProperty("version").GetInt32();
            var sha = spec.GetProperty("sha256").GetString()!;
            using var approvedSpec = await client.PostAsJsonAsync(url + "/interview/approval",
                new { version = specVersion, sha256 = sha }, token);
            approvedSpec.EnsureSuccessStatusCode();

            await RecommendAndApproveAsync(client, url, specVersion, sha, "technology-stack");
            await RecommendAndApproveAsync(client, url, specVersion, sha, "architecture-style");
            var plan = await PlanAsync(client, url, specVersion, sha);

            using var role2 = await client.PutAsJsonAsync(url + "/agent-models/SoftwareEngineer", new { model }, token);
            role2.EnsureSuccessStatusCode();

            await InfrastructureServices.InitializeObservatoryKeyAsync(host.DataDirectory, token);
            var store = configured.Services.GetRequiredService<EfObservatoryCaptureStore>();
            var initial = await store.ReadPolicyAsync(projectId, token);
            using var consent = await client.PutAsJsonAsync(url + "/observatory/recording", new
            {
                expectedRevision = initial.Revision,
                level = "FullProtocol",
                confirmation = initial.ConfirmationFor(RecordingLevel.FullProtocol),
            }, token);
            Assert.Equal(HttpStatusCode.OK, consent.StatusCode);

            var timer = Stopwatch.GetTimestamp();
            using var runStarted = await client.PostAsJsonAsync(url + "/engineering-runs",
                new { planRevision = 1, planSha256 = plan.GetProperty("planSha256").GetString() }, token);
            Assert.Equal(HttpStatusCode.Accepted, runStarted.StatusCode);
            var runId = (await runStarted.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("run").GetProperty("id").GetString()!;
            var contexts = configured.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await contexts.CreateDbContextAsync(token);
            var job = (await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, token)).JobId!.Value;
            var finished = configured.Services.GetRequiredService<IJobQueue>().WaitAsync(job, token);

            // Browser live-rounds polling loop.
            var liveOffsets = new Dictionary<string, long>(StringComparer.Ordinal);
            var liveUpdates = 0;
            var midstreamObserved = false;
            var disconnectSimulated = false;
            while (!finished.IsCompleted)
            {
                using var live = await client.GetAsync(url + "/observatory/live-rounds", token);
                live.EnsureSuccessStatusCode();
                var body = await live.Content.ReadFromJsonAsync<JsonElement>(token);
                foreach (var row in body.GetProperty("rounds").EnumerateArray())
                {
                    var leaseId = row.GetProperty("leaseId").GetString()!;
                    var offset = row.GetProperty("offset").GetInt64();
                    if (offset > liveOffsets.GetValueOrDefault(leaseId, -1))
                    {
                        liveUpdates++;
                        liveOffsets[leaseId] = offset;
                    }

                    midstreamObserved |= row.GetProperty("state").GetString() == "Receiving" && row.GetProperty("frames").GetInt32() > 0;
                }

                // Simulate a browser disconnect mid-stream: stop polling for 500ms, then reconnect.
                if (!disconnectSimulated && midstreamObserved)
                {
                    disconnectSimulated = true;
                    await Task.WhenAny(finished, Task.Delay(500, token));
                }

                await Task.WhenAny(finished, Task.Delay(250, token));
                token.ThrowIfCancellationRequested();
            }

            await finished;
            facts["wallMs"] = Stopwatch.GetElapsedTime(timer).TotalMilliseconds;
            facts["liveUpdates"] = liveUpdates;
            facts["midstreamObserved"] = midstreamObserved;
            facts["disconnectSimulated"] = disconnectSimulated;

            var run = await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, token);
            var captures = await db.ObservatoryCaptures.AsNoTracking().Where(c => c.ProjectId == projectId).ToListAsync(token);
            var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(w => w.RunId == runId).ToListAsync(token);
            facts["runState"] = run.Status.ToString();
            facts["sourceWrites"] = writes.Count;
            facts["captures"] = captures.Count;

            // Browser-perspective capture readback: verify each capture type is readable.
            var safeAnswer = false;
            var nativeCall = false;
            var atlasResult = false;
            foreach (var capture in captures)
            {
                using var response = await client.GetAsync(url + "/observatory/invocations/" + capture.InvocationId +
                    "/captures/" + capture.Id + "?revision=1", token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                var body = (await response.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("content");
                if (capture.Classification == CaptureClassification.Response)
                    safeAnswer |= body.TryGetProperty("segments", out _);
                else if (capture.Classification == CaptureClassification.ProviderResponse)
                    nativeCall |= body.TryGetProperty("nativeCall", out _);
                else if (capture.Classification == CaptureClassification.AtlasResult)
                    atlasResult |= body.TryGetProperty("name", out _);
            }

            facts["safeAnswerReadback"] = safeAnswer;
            facts["nativeCallReadback"] = nativeCall;
            facts["atlasResultReadback"] = atlasResult;

            // Observatory invocation history readable as a browser's Debugger view would.
            var history = await client.GetFromJsonAsync<JsonElement>(url + "/observatory/invocations", token);
            var invocations = history.GetProperty("invocations").EnumerateArray().ToArray();
            Assert.NotEmpty(invocations);
            facts["invocations"] = invocations.Length;

            Assert.Equal(EngineeringRunStatus.Generated, run.Status);
            Assert.Equal(2, writes.Count);
            Assert.True(safeAnswer && atlasResult, "Protected assembled answer and actual Atlas result readable.");
            Assert.True(nativeCall, "Native tool call capture readable from browser.");
            Assert.True(midstreamObserved, "Live streaming frames must be observable before completion.");

            facts["passed"] = true;
        }
        finally
        {
            await File.WriteAllTextAsync(report,
                JsonSerializer.Serialize(facts, new JsonSerializerOptions { WriteIndented = true }),
                CancellationToken.None);
        }
    }
}
