using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>Same real engineering workload with deterministic HTTP responses and no external I/O.
/// Measures observation overhead, not real-model generation time or connected-browser overhead.</summary>
public sealed class ObservatoryOverheadAcceptanceTests
{
    [Fact]
    public async Task Paired_engineering_workloads_measure_operational_overhead()
    {
        if (Environment.GetEnvironmentVariable("CA_AO2_OVERHEAD_QUALIFY") != "1")
        {
            Assert.Skip("Explicit owner-local overhead qualification only.");
        }

        Assert.True(OperatingSystem.IsWindows());
        var report = Environment.GetEnvironmentVariable("CA_AO2_REPORT") ??
            throw new InvalidOperationException("Missing qualification report path.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        var production = Environment.GetEnvironmentVariable("CA_AO2_PRODUCTION_OVERHEAD") == "1";
        var baseline = await Workload(false, token);
        var warm = await Workload(true, token, production: production);
        Assert.Equal(baseline.SourceFingerprint, warm.SourceFingerprint);
        var off = new List<double>();
        var on = new List<double>();
        var observationCounts = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            foreach (var enabled in i % 2 == 0 ? new[] { false, true } : new[] { true, false })
            {
                var result = await Workload(enabled, token, production: enabled && production);
                Assert.Equal(baseline.SourceFingerprint, result.SourceFingerprint);
                Assert.Equal(enabled ? warm.ObservationCount : 0, result.ObservationCount);
                (enabled ? on : off).Add(result.Milliseconds);
                if (enabled)
                {
                    observationCounts.Add(result.ObservationCount);
                }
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
            classification = "MODEL_FREE_PAIRED_SE_REAL_PIPELINE_HTTP_FIXTURE",
            logging = "NORMAL_HOST_INFORMATION_NO_TEST_TRACE_CAPTURE",
            pairs = 5,
            protectedProductionAvailability = production,
            roundsPerRun = 4,
            setupExcluded = true,
            browserConnected = false,
            offSamplesMs = off,
            onSamplesMs = on,
            offMedianMs = offMedian,
            onMedianMs = onMedian,
            addedMs = added,
            allowedMs = allowed,
            observationCounts,
            equivalentSourceFingerprint = true,
        }, new JsonSerializerOptions { WriteIndented = true }), token);
        Assert.True(passed, "Paired SE instrumentation exceeded the existing median overhead budget; inspect the report.");
    }

    [Fact]
    public async Task Protected_modes_measure_incremental_capture_cost_on_identical_workloads()
    {
        if (Environment.GetEnvironmentVariable("CA_AO2_CAPTURE_PERF") != "1")
        {
            Assert.Skip("Explicit owner-local protected capture performance characterization only.");
        }

        Assert.True(OperatingSystem.IsWindows());
        var report = Environment.GetEnvironmentVariable("CA_AO2_CAPTURE_REPORT") ??
            throw new InvalidOperationException("Missing capture performance report path.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var token = timeout.Token;
        RecordingLevel[] levels = [RecordingLevel.Operational, RecordingLevel.Detailed, RecordingLevel.FullProtocol];
        var samples = levels.ToDictionary(level => level, _ => new List<Measurement>());
        string? fingerprint = null;
        foreach (var level in levels)
        {
            var warm = await Workload(true, token, level);
            fingerprint ??= warm.SourceFingerprint;
            Assert.Equal(fingerprint, warm.SourceFingerprint);
        }

        for (var index = 0; index < 5; index++)
        {
            for (var offset = 0; offset < levels.Length; offset++)
            {
                var level = levels[(index + offset) % levels.Length];
                var sample = await Workload(true, token, level);
                Assert.Equal(fingerprint, sample.SourceFingerprint);
                samples[level].Add(sample);
            }
        }

        var baseline = samples[RecordingLevel.Operational].Select(sample => sample.Milliseconds).Order().ElementAt(2);
        var modes = levels.Select(level =>
        {
            var times = samples[level].Select(sample => sample.Milliseconds).ToArray();
            var median = times.Order().ElementAt(2);
            return new
            {
                level = level.ToString(),
                samplesMs = times,
                medianMs = median,
                minMs = times.Min(),
                maxMs = times.Max(),
                addedMs = median - baseline,
                addedPercent = 100 * (median - baseline) / baseline,
                captureCounts = samples[level].Select(sample => sample.CaptureCount).ToArray(),
                observationCounts = samples[level].Select(sample => sample.ObservationCount).ToArray(),
            };
        }).ToArray();
        await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
        {
            classification = "MODEL_FREE_THREE_MODE_CAPTURE_COST_CHARACTERIZATION",
            logging = "NORMAL_HOST_INFORMATION_NO_TEST_TRACE_CAPTURE",
            runsPerMode = 5,
            roundsPerRun = 4,
            setupExcluded = true,
            browserConnected = false,
            equivalentSourceFingerprint = true,
            realModelPerformanceQualified = false,
            modes,
        }, new JsonSerializerOptions { WriteIndented = true }), token);
    }

    private static async Task<Measurement> Workload(bool enabled, CancellationToken token, RecordingLevel? captureLevel = null, bool production = false)
    {
        FixtureChat? transport = null;
        using var host = new TestHost
        {
            ObservatoryEnabled = enabled,
            ProtectedCaptureEnabled = production,
            QualificationNormalLogging = true,
            QualificationChatFactory = (setup, logs) => transport = new FixtureChat(setup, logs),
            QualificationServices = captureLevel is null ? null : services =>
            {
                services.AddSingleton<IProtectedRoundCapture>(provider =>
                {
                    var contexts = provider.GetRequiredService<IDbContextFactory<AppDbContext>>();
                    var clock = provider.GetRequiredService<TimeProvider>();
                    return new EfProtectedRoundCapture(contexts, new EfObservatoryCaptureStore(contexts, clock),
                        new CaptureAssociation(provider.GetRequiredService<IObservatoryHistoryReader>()),
                        new WindowsObservatoryKeyStore(provider.GetRequiredService<SqliteDatabase>().Directory), clock,
                        () => [TestHost.OwnerToken, "private-canary"]);
                });
            },
        };
        host.Chat.PlanReply = ScriptedChat.TwoTaskPlan;
        var (client, url, version, sha) = await ApprovedAsync(host);
        using var authenticated = client;
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var plan = await PlanAsync(client, url, version, sha);
        if (captureLevel is RecordingLevel.Detailed or RecordingLevel.FullProtocol)
        {
            var project = ProjectId.Parse(url.Split('/')[^1]);
            var store = new EfObservatoryCaptureStore(host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>(), TimeProvider.System);
            var keys = new WindowsObservatoryKeyStore(host.DataDirectory);
            keys.Create();
            var initial = await store.ReadPolicyAsync(project, token);
            await store.ChangePolicyAsync(project, 0, captureLevel.Value, initial.ConfirmationFor(captureLevel.Value), true, token);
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
        var milliseconds = Stopwatch.GetElapsedTime(timer).TotalMilliseconds;
        var completed = await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{runId}", token);
        Assert.Equal("Generated", completed.GetProperty("run").GetProperty("state").GetString());
        Assert.NotNull(transport);
        Assert.Equal(4, transport.Calls);
        Assert.Empty(transport.Remaining);
        var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(w => w.RunId == runId)
            .OrderBy(w => w.Sequence).ToListAsync(token);
        Assert.Equal(2, writes.Count);
        var rows = await db.ActivityEvents.AsNoTracking()
            .Where(e => e.ProjectId == run.ProjectId && e.Kind == "ObservatoryInvocationObserved")
            .OrderBy(e => e.Sequence).ToListAsync(token);
        if (enabled)
        {
            Assert.Equal(23, rows.Count);
            Assert.Equal(4, rows.Count(e => e.PayloadJson.Contains("\"stage\":\"ProviderObserved\"", StringComparison.Ordinal)));
            Assert.Equal(4, rows.Count(e => e.PayloadJson.Contains("\"stage\":\"LeaseLinked\"", StringComparison.Ordinal)));
            Assert.Equal(2, rows.Count(e => e.PayloadJson.Contains("\"stage\":\"CandidateAccepted\"", StringComparison.Ordinal)));
            Assert.Single(rows, e => e.PayloadJson.Contains("\"stage\":\"ConsultationAppended\"", StringComparison.Ordinal));
            Assert.Single(rows, e => e.PayloadJson.Contains("\"stage\":\"ValidationRejected\"", StringComparison.Ordinal));
            Assert.All(rows, e => Assert.DoesNotContain("private-canary", e.PayloadJson, StringComparison.Ordinal));
        }
        else
        {
            Assert.Empty(rows);
        }

        var captures = 0;
        if (captureLevel is not null || production)
        {
            captures = await db.ObservatoryCaptures.CountAsync(row => row.ProjectId == run.ProjectId, token);
            Assert.Equal(captureLevel switch
            {
                RecordingLevel.Detailed => 14,
                RecordingLevel.FullProtocol => 22,
                _ => 0,
            }, captures);
            Assert.Equal(captures, await db.ObservatoryCaptureMetadata.CountAsync(row => row.ProjectId == run.ProjectId, token));
        }

        return new Measurement(milliseconds, writes[^1].AfterSourceSha256, rows.Count, captures);
    }

    private sealed record Measurement(double Milliseconds, string SourceFingerprint, int ObservationCount, int CaptureCount);

    internal sealed class FixtureChat(ScriptedChat setup, ILoggerFactory logs,
        Func<int, CancellationToken, Task>? beforeResponse = null, string secret = "private-canary") : IChatClientFactory
    {
        private readonly ConcurrentQueue<string> _responses = new(new[]
        {
            ScriptedChat.Implementation,
            JsonSerializer.Serialize(new { toolRequest = new { name = "atlas.find_symbols", argument = secret } }),
            secret + " invalid response",
            ScriptedChat.AppReply,
        });
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);
        public IEnumerable<string> Remaining => _responses;

        public IChatClient Create(string model, AgentPurpose purpose)
        {
            if (purpose != AgentPurpose.SoftwareEngineer)
            {
                return setup.Create(model, purpose);
            }

            Assert.True(_responses.TryDequeue(out var response), "Unexpected extra SE model round.");
            var ordinal = Interlocked.Increment(ref _calls);
            return new OllamaChatClient(model, purpose, logs.CreateLogger<OllamaChatClient>(),
                new FixtureHandler(response!, ordinal, beforeResponse));
        }
    }

    private sealed class FixtureHandler(string response, int ordinal, Func<int, CancellationToken, Task>? beforeResponse) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(new Uri("http://127.0.0.1:11434/api/chat"), request.RequestUri);
            if (beforeResponse is not null)
            {
                await beforeResponse(ordinal, cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    message = new { role = "assistant", content = response },
                    done = true,
                    done_reason = "stop",
                    prompt_eval_count = 100,
                    eval_count = 30,
                    total_duration = 9000,
                }),
            };
        }
    }
}
