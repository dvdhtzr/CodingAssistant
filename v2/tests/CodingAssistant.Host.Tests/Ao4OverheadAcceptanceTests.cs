using System.Collections.Concurrent;
using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Activity;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace CodingAssistant.Host.Tests;

/// <summary>Same disposable real Host workflows with deterministic models, paired feature off/on.
/// This is operational host overhead, not an actual-model or browser measurement.</summary>
public sealed class Ao4OverheadAcceptanceTests
{
    [Fact]
    public async Task Paired_six_role_host_workloads_measure_operational_overhead()
    {
        if (Environment.GetEnvironmentVariable("CA_AO4_PAIRED_QUALIFY") != "1")
        {
            Assert.Skip("Explicit owner-local AO4 paired qualification only.");
        }

        Assert.True(OperatingSystem.IsWindows());
        var report = Environment.GetEnvironmentVariable("CA_AO4_PAIRED_REPORT")
            ?? throw new InvalidOperationException("Missing AO4 paired report.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var token = timeout.Token;
        var profile = Environment.GetEnvironmentVariable("CA_AO4_PROFILE") == "1";
        const int pairCount = 10;
        var baseline = await Workload(false, token, profile);
        var warm = await Workload(true, token, profile);
        Assert.Equal(baseline.SourceFingerprints, warm.SourceFingerprints);
        Assert.Equal(baseline.LeaseStates, warm.LeaseStates);
        Assert.Equal(45, warm.Observations);
        Assert.Equal(6, warm.Artifacts);
        var off = new List<double>();
        var on = new List<double>();
        var counts = new List<int>();
        var artifactCounts = new List<int>();
        var profiles = new List<object>();
        for (var i = 0; i < pairCount; i++)
        {
            foreach (var enabled in i % 2 == 0 ? new[] { false, true } : new[] { true, false })
            {
                var sample = await Workload(enabled, token, profile);
                Assert.Equal(baseline.SourceFingerprints, sample.SourceFingerprints);
                Assert.Equal(baseline.LeaseStates, sample.LeaseStates);
                Assert.Equal(enabled ? warm.Observations : 0, sample.Observations);
                Assert.Equal(enabled ? warm.Artifacts : 0, sample.Artifacts);
                (enabled ? on : off).Add(sample.Milliseconds);
                if (profile)
                {
                    profiles.Add(new
                    {
                        pair = i + 1,
                        enabled,
                        workloadMs = sample.Milliseconds,
                        engineeringMs = sample.EngineeringMilliseconds,
                        reviewMs = sample.ReviewMilliseconds,
                        operations = sample.Timings.GroupBy(t => t.Kind).Select(g => new
                        {
                            kind = g.Key,
                            calls = g.Count(),
                            rows = g.Sum(t => t.Rows),
                            totalMs = g.Sum(t => t.Milliseconds),
                            maxMs = g.Max(t => t.Milliseconds),
                        }).OrderBy(g => g.kind, StringComparer.Ordinal).ToArray(),
                    });
                }
                if (enabled)
                {
                    counts.Add(sample.Observations);
                    artifactCounts.Add(sample.Artifacts);
                }
            }
        }

        var offMedian = Median(off);
        var onMedian = Median(on);
        var pairDifferences = on.Zip(off, (enabled, disabled) => enabled - disabled).ToArray();
        var added = onMedian - offMedian;
        var allowed = Math.Max(100, offMedian * .05);
        var passed = added <= allowed;
        await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
        {
            passed,
            classification = "MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS",
            pairs = pairCount,
            completionMode = "ExactDurableJobWait",
            balancedPairOrder = true,
            warmupExcluded = true,
            hostStartupExcluded = true,
            browserConnected = false,
            actualInference = false,
            equivalentSourceFingerprints = true,
            equivalentRoleLeaseStates = true,
            roles = new[] { "ProductOwner", "SolutionArchitect", "TechnicalLead", "SoftwareEngineer", "LeadSoftwareEngineer", "QaEngineer" },
            offSamplesMs = off,
            onSamplesMs = on,
            offMedianMs = offMedian,
            onMedianMs = onMedian,
            pairDifferencesMs = pairDifferences,
            pairedDifferenceMedianMs = Median(pairDifferences),
            offRangeMs = new[] { off.Min(), off.Max() },
            onRangeMs = new[] { on.Min(), on.Max() },
            addedMs = added,
            allowedMs = allowed,
            observationCounts = counts,
            artifactCounts,
            diagnosticProfiling = profile,
            profileSchemaVersion = profile ? 2 : 0,
            profiles,
        }, new JsonSerializerOptions { WriteIndented = true }), token);
        Assert.True(passed, "AO4 paired median overhead exceeds the approved budget.");
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    private static async Task<Measurement> Workload(bool enabled, CancellationToken token, bool profile)
    {
        var timings = new ConcurrentQueue<OperationTiming>();
        using var host = new TestHost
        {
            ObservatoryEnabled = enabled,
            RoleObservationEnabled = enabled,
            QualificationNormalLogging = true,
            QualificationServices = profile ? services => InstallProfilers(services, timings) : null,
        };
        _ = host.Services;
        using var receiptProfile = profile
            ? new Ao4ReceiptProfile((kind, rows, milliseconds) => timings.Enqueue(new(kind, rows, milliseconds)))
            : null;
        var start = Stopwatch.GetTimestamp();
        await new EngineeringEndpointTests(host).CheckApprovedPlanWorkflowAsync(waitForDurableJob: true);
        var reviewStart = Stopwatch.GetTimestamp();
        await new VerificationScopeTests(host).Qa_and_Lead_share_the_ledger_but_cannot_read_or_cancel_each_others_reviews();
        var end = Stopwatch.GetTimestamp();
        receiptProfile?.Dispose();
        var elapsed = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
        token.ThrowIfCancellationRequested();
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token);
        var fingerprints = (await db.EngineeringSourceWrites.AsNoTracking().Select(w => w.AfterSourceSha256)
            .ToArrayAsync(token)).Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(fingerprints);
        var leases = await db.InferenceLeases.AsNoTracking().Select(l => new { l.Role, l.State }).ToArrayAsync(token);
        var states = leases.Select(l => l.Role.ToString() + ":" + l.State).Order(StringComparer.Ordinal).ToArray();
        var rows = await db.ActivityEvents.AsNoTracking().Where(e => e.Kind == "ObservatoryInvocationObserved")
            .Select(e => e.Actor).ToArrayAsync(token);
        if (enabled)
        {
            Assert.Equal(6, rows.Distinct().Count());
        }
        else
        {
            Assert.Empty(rows);
        }

        Assert.False(await db.NativePilotAttempts.AnyAsync(token));
        Assert.False(await db.M1RunIntents.AnyAsync(token));
        Assert.False(await db.SourceSmokeReceipts.AnyAsync(token));
        var artifacts = await db.ActivityEvents.CountAsync(e => e.Kind == "ObservatoryArtifactSaved", token);
        return new(elapsed, fingerprints, states, rows.Length, artifacts,
            Stopwatch.GetElapsedTime(start, reviewStart).TotalMilliseconds,
            Stopwatch.GetElapsedTime(reviewStart, end).TotalMilliseconds, timings.ToArray());
    }

    // Qualification-only decorators preserve the real storage implementation, atomic pair writes,
    // notifications, cancellation and errors. They add no database operations or log payloads.
    private static void InstallProfilers(IServiceCollection services, ConcurrentQueue<OperationTiming> timings)
    {
        var writer = services.Last(d => d.ServiceType == typeof(IActivityWriter));
        var writerFactory = writer.ImplementationFactory ?? throw new InvalidOperationException("Expected real activity store factory.");
        services.Remove(writer);
        services.AddSingleton<IActivityWriter>(provider =>
            new TimedWriter((IActivityWriter)writerFactory(provider), timings));

        var notifier = services.Last(d => d.ServiceType == typeof(IActivityNotifier));
        var notifierType = notifier.ImplementationType ?? throw new InvalidOperationException("Expected real notification implementation.");
        services.Remove(notifier);
        services.AddSingleton<IActivityNotifier>(provider =>
            new TimedNotifier((IActivityNotifier)ActivatorUtilities.CreateInstance(provider, notifierType), timings));
    }

    private sealed class TimedWriter(IActivityWriter inner, ConcurrentQueue<OperationTiming> timings)
        : IActivityWriter, IObservatoryObservationPairWriter, IObservatoryObservationBatchWriter
    {
        public async Task AppendAsync(ActivityEvent activity, CancellationToken cancellation)
        {
            using var scope = Ao4PerformanceDiagnostics.Start(activity.Kind == "ObservatoryInvocationObserved"
                ? "writer.observation-single" : "writer.ordinary-activity");
            var start = Stopwatch.GetTimestamp();
            try
            {
                await inner.AppendAsync(activity, cancellation);
            }
            finally
            {
                timings.Enqueue(new(activity.Kind == "ObservatoryInvocationObserved" ? "observation-single" : "ordinary-activity",
                    1, Stopwatch.GetElapsedTime(start).TotalMilliseconds));
            }
        }

        public async Task AppendPairAsync(ActivityEvent first, ActivityEvent second, CancellationToken cancellation)
        {
            var pairs = inner as IObservatoryObservationPairWriter ??
                throw new InvalidOperationException("Real atomic observation pair writer required.");
            using var scope = Ao4PerformanceDiagnostics.Start("writer.observation-pair");
            var start = Stopwatch.GetTimestamp();
            try
            {
                await pairs.AppendPairAsync(first, second, cancellation);
            }
            finally
            {
                timings.Enqueue(new("observation-pair", 2, Stopwatch.GetElapsedTime(start).TotalMilliseconds));
            }
        }

        public async Task AppendBatchAsync(IReadOnlyList<ActivityEvent> observations, CancellationToken cancellation)
        {
            var batch = inner as IObservatoryObservationBatchWriter ??
                throw new InvalidOperationException("Real atomic observation batch writer required.");
            using var scope = Ao4PerformanceDiagnostics.Start("writer.observation-batch");
            var start = Stopwatch.GetTimestamp();
            try
            {
                await batch.AppendBatchAsync(observations, cancellation);
            }
            finally
            {
                timings.Enqueue(new("observation-batch", observations.Count, Stopwatch.GetElapsedTime(start).TotalMilliseconds));
            }
        }
    }

    private sealed class TimedNotifier(IActivityNotifier inner, ConcurrentQueue<OperationTiming> timings) : IActivityNotifier
    {
        public async Task NotifyAsync(ProjectId projectId, CancellationToken cancellation)
        {
            var start = Stopwatch.GetTimestamp();
            try
            {
                await inner.NotifyAsync(projectId, cancellation);
            }
            finally
            {
                timings.Enqueue(new("notification", 0, Stopwatch.GetElapsedTime(start).TotalMilliseconds));
            }
        }
    }

    private sealed record OperationTiming(string Kind, int Rows, double Milliseconds);

    private sealed record Measurement(double Milliseconds, string[] SourceFingerprints, string[] LeaseStates, int Observations, int Artifacts,
        double EngineeringMilliseconds, double ReviewMilliseconds, OperationTiming[] Timings);
}
