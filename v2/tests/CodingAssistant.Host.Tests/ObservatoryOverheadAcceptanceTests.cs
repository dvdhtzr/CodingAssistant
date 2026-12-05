using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Infrastructure.Persistence;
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
        var baseline = await Workload(false, token);
        var warm = await Workload(true, token);
        Assert.Equal(baseline.SourceFingerprint, warm.SourceFingerprint);
        var off = new List<double>();
        var on = new List<double>();
        var observationCounts = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            foreach (var enabled in i % 2 == 0 ? new[] { false, true } : new[] { true, false })
            {
                var result = await Workload(enabled, token);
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

    private static async Task<Measurement> Workload(bool enabled, CancellationToken token)
    {
        FixtureChat? transport = null;
        using var host = new TestHost
        {
            ObservatoryEnabled = enabled,
            QualificationNormalLogging = true,
            QualificationChatFactory = (setup, logs) => transport = new FixtureChat(setup, logs),
        };
        host.Chat.PlanReply = ScriptedChat.TwoTaskPlan;
        var (client, url, version, sha) = await ApprovedAsync(host);
        using var authenticated = client;
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var plan = await PlanAsync(client, url, version, sha);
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

        return new Measurement(milliseconds, writes[^1].AfterSourceSha256, rows.Count);
    }

    private sealed record Measurement(double Milliseconds, string SourceFingerprint, int ObservationCount);

    internal sealed class FixtureChat(ScriptedChat setup, ILoggerFactory logs,
        Func<int, CancellationToken, Task>? beforeResponse = null) : IChatClientFactory
    {
        private readonly ConcurrentQueue<string> _responses = new(new[]
        {
            ScriptedChat.Implementation,
            """{"toolRequest":{"name":"atlas.find_symbols","argument":"private-canary"}}""",
            "private-canary invalid response",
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
