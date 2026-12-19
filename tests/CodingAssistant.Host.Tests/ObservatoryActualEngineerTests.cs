using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>Explicit owner-local fixture: scripted planning, actual nonstreaming SE transport, real
/// Kestrel/SQLite/browser. Never builds or executes generated source.</summary>
public sealed class ObservatoryActualEngineerTests
{
    [Fact]
    public async Task Actual_local_engineer_metadata_matches_persisted_browser_readback()
    {
        if (Environment.GetEnvironmentVariable("CA_AO2_LIVE") != "1")
        {
            Assert.Skip("Explicit owner-local actual SE qualification only.");
        }

        Assert.True(OperatingSystem.IsWindows());
        var model = Required("CA_AO2_MODEL");
        var web = Required("CA_AO2_WEB");
        var node = Required("CA_AO2_NODE");
        var report = Required("CA_AO2_REPORT");
        var hostRoot = Path.GetFullPath(Path.Combine(web, "..", "CodingAssistant.Host"));
        Assert.True(File.Exists(Path.Combine(hostRoot, "wwwroot", "observatory", "index.html")));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        var token = timeout.Token;
        _ = await RunLiveAsync(hostRoot, model, web, node, report, null, token);
    }

    [Fact]
    public async Task Actual_local_protected_capture_is_correlated_and_measured()
    {
        if (Environment.GetEnvironmentVariable("CA_AO2_PROTECTED_LIVE") != "1")
        {
            Assert.Skip("Explicit owner-local protected SE qualification only.");
        }

        Assert.True(OperatingSystem.IsWindows());
        var model = Required("CA_AO2_MODEL");
        var web = Required("CA_AO2_WEB");
        var node = Required("CA_AO2_NODE");
        var report = Required("CA_AO2_REPORT");
        var hostRoot = Path.GetFullPath(Path.Combine(web, "..", "CodingAssistant.Host"));
        Assert.True(File.Exists(Path.Combine(hostRoot, "wwwroot", "observatory", "index.html")));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(60));
        var token = timeout.Token;
        RecordingLevel[] levels = [RecordingLevel.Operational, RecordingLevel.Detailed, RecordingLevel.FullProtocol];
        var samples = new List<LiveMeasurement>();
        // Three rotated triplets, fresh disposable Host/project each time. No synthetic
        // provider delay, fixed installed model/settings, no browser during timed work.
        for (var index = 0; index < 3; index++)
        {
            for (var offset = 0; offset < levels.Length; offset++)
            {
                var level = levels[(index + offset) % levels.Length];
                var sampleReport = report + "." + index + "." + level + ".json";
                try
                {
                    samples.Add(await RunLiveAsync(hostRoot, model, web, node, sampleReport, level, token));
                }
                finally
                {
                    File.Delete(sampleReport);
                    File.Delete(sampleReport + ".input.json");
                }
            }
        }

        Assert.Single(samples.Select(sample => sample.Digest).Distinct());
        var modes = levels.Select(level =>
        {
            var group = samples.Where(sample => sample.Level == level.ToString()).ToArray();
            return new
            {
                level = level.ToString(),
                wallMedianMs = group.Select(sample => sample.WallMs).Order().ElementAt(1),
                wallMinMs = group.Min(sample => sample.WallMs),
                wallMaxMs = group.Max(sample => sample.WallMs),
                captureMedianMs = group.Select(sample => sample.CaptureMs).Order().ElementAt(1),
                capturePercentMedian = group.Select(sample => sample.CapturePercent).Order().ElementAt(1),
                samples = group,
            };
        }).ToArray();
        var equivalent = samples.Select(sample => (sample.Rounds, sample.Consultations, sample.State, sample.Terminal))
            .Distinct().Count() == 1;
        // Direct awaited callback cost is measured within each run; no attribution
        // of different token counts, retries or source outcomes to capture.
        var targetMet = samples.All(sample => sample.CapturePercent <= 10);
        await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
        {
            passed = targetMet,
            classification = "ACTUAL_LOCAL_SE_PROTECTED_CAPTURE_CALLBACK_COST",
            model,
            digest = samples[0].Digest,
            runsPerMode = 3,
            setupExcluded = true,
            browserConnectedDuringTiming = false,
            sameRoundConsultationAndOutcomeShape = equivalent,
            equivalentGeneratedSourceAsserted = false,
            directCaptureTargetPercent = 10,
            directCaptureTargetMet = targetMet,
            modes,
        }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }), token);
        Assert.True(targetMet, "Actual awaited protected capture callback cost exceeded the 10% target; inspect the safe report.");
    }

    [Fact]
    public async Task Actual_production_composition_captures_only_after_explicit_consent_and_browser_reads_it()
    {
        if (Environment.GetEnvironmentVariable("CA_AO2_PRODUCTION_LIVE") != "1")
        {
            Assert.Skip("Explicit owner-local production composition qualification only.");
        }

        Assert.True(OperatingSystem.IsWindows());
        var model = Required("CA_AO2_MODEL");
        var web = Required("CA_AO2_WEB");
        var node = Required("CA_AO2_NODE");
        var report = Required("CA_AO2_REPORT");
        var hostRoot = Path.GetFullPath(Path.Combine(web, "..", "CodingAssistant.Host"));
        Assert.True(File.Exists(Path.Combine(hostRoot, "wwwroot", "observatory", "index.html")));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        var token = timeout.Token;
        var browserReport = report + ".browser.json";
        try
        {
            var sample = await RunLiveAsync(hostRoot, model, web, node, browserReport, RecordingLevel.FullProtocol, token,
                production: true);
            await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
            {
                passed = true,
                classification = "ACTUAL_LOCAL_SE_PRODUCTION_COMPOSITION",
                model,
                digest = sample.Digest,
                sourceOutcome = sample.State,
                terminal = sample.Terminal,
                rounds = sample.Rounds,
                consultations = sample.Consultations,
                captureCount = sample.CaptureCount,
                omittedCount = sample.OmittedCount,
                promptTokens = sample.PromptTokens,
                evalTokens = sample.EvalTokens,
                wallMs = sample.WallMs,
                explicitProjectConsent = true,
                productionRegistration = true,
                browserCorrelation = true,
                captureOverheadMeasured = false,
            }, new JsonSerializerOptions { WriteIndented = true }), token);
        }
        finally
        {
            File.Delete(browserReport);
            File.Delete(browserReport + ".input.json");
        }
    }

    private static async Task<LiveMeasurement> RunLiveAsync(string hostRoot, string model, string web, string node,
        string report, RecordingLevel? level, CancellationToken token, bool production = false)
    {
        await using var host = new LiveHost(hostRoot, model, level, production);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", host.Owner);
        var status = await client.GetFromJsonAsync<JsonElement>("/api/status", token);
        Assert.False(status.GetProperty("executionEnabled").GetBoolean());
        var catalog = host.Services.GetRequiredService<IModelCatalog>();
        Assert.Contains(model, await catalog.ListAsync(token));
        var digest = await catalog.DigestAsync(model, token);
        Assert.True(Sha256Hex.IsValid(digest), "Installed model digest must be observable before qualification.");

        var project = await Json(await client.PostAsJsonAsync("/api/projects", new
        {
            requestId = HexId.New(),
            title = "AO2 TEST FIXTURE — actual local engineer",
            objective = "Create a simple offline notes page using HTML only.",
        }, token));
        var id = project.GetProperty("id").GetString()!;
        var url = $"/api/projects/{id}";
        await Json(await client.PostAsJsonAsync(url + "/interview/turns", new { expectedSequence = 0, model }, token));
        await Json(await client.PostAsJsonAsync(url + "/interview/turns",
            new { expectedSequence = 1, message = "A simple offline notes page for one person." }, token));
        var spec = (await Json(await client.PostAsJsonAsync(url + "/interview/specifications", new { expectedSequence = 3 }, token)))
            .GetProperty("specification");
        var version = spec.GetProperty("version").GetInt32();
        var sha = spec.GetProperty("sha256").GetString()!;
        await Json(await client.PostAsJsonAsync(url + "/interview/approval", new { version, sha256 = sha }, token));
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var plan = await PlanAsync(client, url, version, sha);
        await Json(await client.PutAsJsonAsync(url + "/agent-models/SoftwareEngineer", new { model }, token));
        var projectId = ProjectId.Parse(id);
        if (level is RecordingLevel.Detailed or RecordingLevel.FullProtocol)
        {
            var store = new EfObservatoryCaptureStore(host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>(), TimeProvider.System);
            var initial = await store.ReadPolicyAsync(projectId, token);
            if (production)
            {
                Assert.Equal(RecordingPolicy.Default(projectId), initial);
                Assert.False(host.Services.GetRequiredService<IObservatoryKeyStatus>().IsAvailable());
                await InfrastructureServices.InitializeObservatoryKeyAsync(host.DataDirectory, token);
                using var consent = host.CreateClient();
                consent.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", host.Owner);
                consent.DefaultRequestHeaders.Add("Origin", consent.BaseAddress!.GetLeftPart(UriPartial.Authority));
                consent.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
                consent.DefaultRequestHeaders.Add("X-CodingAssistant-Client", "observatory-recording");
                using var response = await consent.PutAsJsonAsync(url + "/observatory/recording", new
                {
                    expectedRevision = 0,
                    level = level.Value.ToString(),
                    confirmation = initial.ConfirmationFor(level.Value),
                }, token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var granted = await response.Content.ReadFromJsonAsync<JsonElement>(token);
                Assert.Equal("CurrentConsent", granted.GetProperty("reason").GetString());
                Assert.True(granted.GetProperty("protectedKeyReady").GetBoolean());
            }
            else
            {
                new WindowsObservatoryKeyStore(host.DataDirectory).Create();
                await store.ChangePolicyAsync(projectId, 0, level.Value, initial.ConfirmationFor(level.Value), true, token);
            }
        }

        var timer = Stopwatch.GetTimestamp();
        using var started = await client.PostAsJsonAsync(url + "/engineering-runs", new
        {
            planRevision = 1,
            planSha256 = plan.GetProperty("planSha256").GetString(),
        }, token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("run").GetProperty("id").GetString()!;
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token);
        var run = await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, token);
        var job = run.JobId ?? throw new InvalidOperationException("Engineering job not attached.");
        await host.Services.GetRequiredService<IJobQueue>().WaitAsync(job, token);
        var wallMs = Stopwatch.GetElapsedTime(timer).TotalMilliseconds;
        var history = await client.GetFromJsonAsync<JsonElement>(url + "/observatory/invocations", token);
        var entry = Assert.Single(history.GetProperty("invocations").EnumerateArray());
        var invocation = entry.GetProperty("invocationId").GetString()!;
        var watermark = history.GetProperty("watermark").GetInt64();
        var detail = await client.GetFromJsonAsync<JsonElement>(
            $"{url}/observatory/invocations/{invocation}?watermark={watermark}", token);
        var rows = detail.GetProperty("events").EnumerateArray().ToArray();
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("nextAfter").ValueKind);
        var providers = rows.Where(r => r.GetProperty("payload").GetProperty("stage").GetString() == "ProviderObserved").ToArray();
        Assert.NotEmpty(providers);
        var leases = (await client.GetFromJsonAsync<JsonElement>(url + "/inference-leases?limit=200", token))
            .GetProperty("leases").EnumerateArray().ToArray();
        var linked = rows.Where(r => r.GetProperty("payload").GetProperty("stage").GetString() == "LeaseLinked")
            .Select(r => r.GetProperty("payload").GetProperty("leaseId").GetString()).ToArray();
        Assert.All(providers, row =>
        {
            var payload = row.GetProperty("payload");
            var binding = payload.GetProperty("workBinding");
            Assert.Equal(runId, binding.GetProperty("runId").GetString());
            Assert.Equal(job.Value, binding.GetProperty("jobId").GetString());
            Assert.Equal("notes-page", binding.GetProperty("workItemId").GetString());
            var leaseId = payload.GetProperty("leaseId").GetString();
            Assert.Contains(leaseId, linked);
            var lease = Assert.Single(leases, l => l.GetProperty("id").GetString() == leaseId);
            Assert.Equal(model, lease.GetProperty("model").GetString());
            Assert.Equal("SoftwareEngineer", lease.GetProperty("role").GetString());
        });
        var observed = providers.LastOrDefault(row =>
        {
            var provider = row.GetProperty("payload").GetProperty("provider");
            var completion = provider.GetProperty("completion");
            return provider.GetProperty("outcome").GetString() == "AnswerReturned" &&
                completion.ValueKind == JsonValueKind.Object &&
                completion.GetProperty("doneReason").GetString() == "stop" &&
                completion.GetProperty("promptEvalCount").ValueKind == JsonValueKind.Number &&
                completion.GetProperty("evalCount").ValueKind == JsonValueKind.Number;
        });
        Assert.Equal(JsonValueKind.Object, observed.ValueKind);
        var observedPayload = observed.GetProperty("payload");
        var observedLease = Assert.Single(leases, l => l.GetProperty("id").GetString() == observedPayload.GetProperty("leaseId").GetString());
        Assert.Equal("ResponseAccepted", observedLease.GetProperty("state").GetString());
        Assert.Equal(digest, observedLease.GetProperty("modelDigest").GetString());
        Assert.Equal(digest, await catalog.DigestAsync(model, token));
        var completed = await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{runId}", token);
        var state = completed.GetProperty("run").GetProperty("state").GetString();
        var terminal = rows[^1].GetProperty("payload").GetProperty("stage").GetString();

        var captureMs = host.TimedCapture?.Milliseconds ?? 0;
        var capturePercent = 100 * captureMs / Math.Max(1, wallMs - captureMs);
        var captureCount = 0;
        var omittedCount = 0;
        var consultations = rows.Count(row => row.GetProperty("payload").GetProperty("stage").GetString() == "ConsultationAppended");
        string? captureId = null;
        if (level is not null)
        {
            var captures = await db.ObservatoryCaptures.AsNoTracking().Where(row => row.ProjectId == projectId).ToListAsync(token);
            captureCount = captures.Count;
            Assert.Equal(captureCount, await db.ObservatoryCaptureMetadata.CountAsync(row => row.ProjectId == projectId, token));
            if (level == RecordingLevel.Operational)
            {
                Assert.Empty(captures);
            }
            else
            {
                var successfulTransportRounds = providers.Count(row =>
                    row.GetProperty("payload").GetProperty("provider").GetProperty("outcome").GetString() is "AnswerReturned" or "AnswerRejected");
                Assert.Equal(successfulTransportRounds * (level == RecordingLevel.Detailed ? 3 : 5) + consultations * 2, captureCount);
                Assert.NotEmpty(captures);
                var association = new CaptureAssociation(host.Services.GetRequiredService<IObservatoryHistoryReader>());
                foreach (var capture in captures)
                {
                    Assert.Equal(invocation, capture.InvocationId);
                    Assert.Equal(level.Value, capture.Level);
                    var leaseId = rows.Single(row => row.GetProperty("payload").GetProperty("stage").GetString() == "LeaseLinked" &&
                        row.GetProperty("payload").GetProperty("round").GetInt32() == capture.Round)
                        .GetProperty("payload").GetProperty("leaseId").GetString()!;
                    Assert.NotNull(await association.ResolveAsync(capture.Identity(), leaseId, token));
                    using var response = await client.GetAsync(url + "/observatory/invocations/" + invocation +
                        "/captures/" + capture.Id + "?revision=1", token);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    Assert.True(response.Headers.CacheControl?.NoStore);
                    var body = await response.Content.ReadFromJsonAsync<JsonElement>(token);
                    Assert.Equal(capture.Id, body.GetProperty("capture").GetProperty("captureId").GetString());
                    var content = body.GetProperty("content");
                    Assert.False(content.GetRawText().Contains(host.Owner, StringComparison.Ordinal), "Owner secret in protected content.");
                    if (content.TryGetProperty("omitted", out var omitted) && omitted.ValueKind == JsonValueKind.True)
                    {
                        omittedCount++;
                    }

                    if (capture.Classification == CaptureClassification.Response && capture.Round == observedPayload.GetProperty("round").GetInt32())
                    {
                        captureId = capture.Id;
                    }
                }

                Assert.NotNull(captureId);
            }
        }

        // The local model need not satisfy the source contract for provider metadata qualification.
        // Keep the separate actual source outcome truthful.
        var expected = new
        {
            project = id,
            invocation,
            runId,
            jobId = job.Value,
            model,
            digest,
            state,
            terminal,
            sequence = observed.GetProperty("sequence").GetInt64(),
            leaseId = observedPayload.GetProperty("leaseId").GetString(),
            round = observedPayload.GetProperty("round").GetInt32(),
            provider = observedPayload.GetProperty("provider"),
            protectedLevel = level?.ToString(),
            captureId,
        };
        var evidence = report + ".input.json";
        await File.WriteAllTextAsync(evidence, JsonSerializer.Serialize(expected), token);
        var start = new ProcessStartInfo(node)
        {
            WorkingDirectory = web,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(Path.Combine(web, "tests", "owner-se-acceptance.mjs"));
        start.ArgumentList.Add(client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        start.ArgumentList.Add(evidence);
        start.ArgumentList.Add(report);
        using var browser = Process.Start(start) ?? throw new InvalidOperationException("Browser harness failed to start.");
        var stdout = browser.StandardOutput.ReadToEndAsync(token);
        var stderr = browser.StandardError.ReadToEndAsync(token);
        try
        {
            await browser.WaitForExitAsync(token);
            _ = await stdout;
            _ = await stderr;
            Assert.True(browser.ExitCode == 0, "Actual browser correlation failed; no pass report established.");
            Assert.True(File.Exists(report));
            using var browserReport = JsonDocument.Parse(await File.ReadAllTextAsync(report, token));
            Assert.True(browserReport.RootElement.GetProperty("passed").GetBoolean());
            Assert.Equal(level is RecordingLevel.Detailed or RecordingLevel.FullProtocol,
                browserReport.RootElement.GetProperty("protectedReadback").GetBoolean());
        }
        finally
        {
            if (!browser.HasExited)
            {
                browser.Kill(entireProcessTree: true);
                await browser.WaitForExitAsync(CancellationToken.None);
            }

            File.Delete(evidence);
        }

        return new LiveMeasurement(level?.ToString() ?? "Operational", digest!, wallMs, captureMs, capturePercent,
            providers.Length, consultations, state ?? "Unknown", terminal ?? "Unknown", captureCount, omittedCount,
            providers.Sum(row => Count(row, "promptEvalCount")), providers.Sum(row => Count(row, "evalCount")));

        static long Count(JsonElement row, string field)
        {
            var completion = row.GetProperty("payload").GetProperty("provider").GetProperty("completion");
            return completion.ValueKind == JsonValueKind.Object && completion.TryGetProperty(field, out var value) &&
                value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var count) ? count : 0;
        }
    }

    private sealed record LiveMeasurement(string Level, string Digest, double WallMs, double CaptureMs, double CapturePercent,
        int Rounds, int Consultations, string State, string Terminal, int CaptureCount, int OmittedCount, long PromptTokens, long EvalTokens);

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException("Missing owner qualification setting: " + name);

    private sealed class LiveHost : WebApplicationFactory<Program>
    {
        private readonly string _root;
        private readonly string _model;
        private readonly RecordingLevel? _level;
        private readonly bool _production;
        private readonly string _data = Path.Combine(Path.GetTempPath(), "ca-v2-ao2-" + Guid.NewGuid().ToString("N"));

        public string Owner { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

        public string DataDirectory => _data;

        public TimedProtectedCapture? TimedCapture { get; private set; }

        public LiveHost(string root, string model, RecordingLevel? level, bool production)
        {
            _root = root;
            _model = model;
            _level = level;
            _production = production;
            UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseContentRoot(_root);
            builder.UseSetting("CodingAssistant:OwnerToken", Owner);
            builder.UseSetting("CodingAssistant:DataDirectory", _data);
            builder.UseSetting("CodingAssistant:ObservatoryEnabled", "true");
            builder.UseSetting("CodingAssistant:ObservatoryProtectedCaptureEnabled", _production ? "true" : "false");
            builder.UseSetting("CodingAssistant:Models:Interview", _model);
            builder.UseSetting("CodingAssistant:Models:Coder", _model);
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IChatClientFactory, QualificationChat>();
                if (_level is not null && !_production)
                {
                    services.AddSingleton<IProtectedRoundCapture>(provider =>
                    {
                        var contexts = provider.GetRequiredService<IDbContextFactory<AppDbContext>>();
                        var clock = provider.GetRequiredService<TimeProvider>();
                        return TimedCapture = new TimedProtectedCapture(new EfProtectedRoundCapture(contexts,
                            new EfObservatoryCaptureStore(contexts, clock),
                            new CaptureAssociation(provider.GetRequiredService<IObservatoryHistoryReader>()),
                            new WindowsObservatoryKeyStore(_data), clock, () => [Owner]));
                    });
                    services.AddSingleton<IProtectedCaptureReader>(provider =>
                    {
                        var contexts = provider.GetRequiredService<IDbContextFactory<AppDbContext>>();
                        var clock = provider.GetRequiredService<TimeProvider>();
                        return new EfProtectedCaptureReader(contexts, new EfObservatoryCaptureStore(contexts, clock),
                            new WindowsObservatoryKeyStore(_data), clock, () => [Owner]);
                    });
                }
            });
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_data))
            {
                Directory.Delete(_data, recursive: true);
            }
        }
    }

    private sealed class TimedProtectedCapture(IProtectedRoundCapture inner) : IProtectedRoundCapture
    {
        private long _ticks;

        public double Milliseconds => TimeSpan.FromSeconds((double)Interlocked.Read(ref _ticks) / Stopwatch.Frequency).TotalMilliseconds;

        public Task<RecordingPolicy?> BeginAsync(AgentCall call, string leaseId, CancellationToken cancellation) =>
            MeasureAsync(() => inner.BeginAsync(call, leaseId, cancellation));

        public Task<bool> RecordAsync(AgentCall call, string leaseId, RecordingPolicy policy, string requestBody,
            string responseBody, string? answer, CancellationToken cancellation) =>
            MeasureAsync(() => inner.RecordAsync(call, leaseId, policy, requestBody, responseBody, answer, cancellation));

        public Task<bool> RecordConsultationAsync(AgentCall call, string leaseId, RecordingPolicy policy, int ordinal,
            AtlasInspection inspection, string request, string result, CancellationToken cancellation) =>
            MeasureAsync(() => inner.RecordConsultationAsync(call, leaseId, policy, ordinal, inspection, request, result, cancellation));

        private async Task<T> MeasureAsync<T>(Func<Task<T>> action)
        {
            var start = Stopwatch.GetTimestamp();
            try
            {
                return await action();
            }
            finally
            {
                Interlocked.Add(ref _ticks, Stopwatch.GetTimestamp() - start);
            }
        }
    }

    private sealed class QualificationChat(ILoggerFactory logs) : IChatClientFactory
    {
        private readonly ScriptedChat _setup = new();

        public IChatClient Create(string model, AgentPurpose purpose) =>
            purpose == AgentPurpose.SoftwareEngineer
                ? new OllamaChatClient(model, purpose, logs.CreateLogger<OllamaChatClient>())
                : _setup.Create(model, purpose);
    }
}
