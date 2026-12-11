using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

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
        var baseline = await Workload(false, token);
        var warm = await Workload(true, token);
        Assert.Equal(baseline.SourceFingerprints, warm.SourceFingerprints);
        Assert.Equal(baseline.LeaseStates, warm.LeaseStates);
        var off = new List<double>();
        var on = new List<double>();
        var counts = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            foreach (var enabled in i % 2 == 0 ? new[] { false, true } : new[] { true, false })
            {
                var sample = await Workload(enabled, token);
                Assert.Equal(baseline.SourceFingerprints, sample.SourceFingerprints);
                Assert.Equal(baseline.LeaseStates, sample.LeaseStates);
                (enabled ? on : off).Add(sample.Milliseconds);
                if (enabled)
                {
                    counts.Add(sample.Observations);
                }
            }
        }

        var offMedian = off.Order().ElementAt(2);
        var onMedian = on.Order().ElementAt(2);
        var added = onMedian - offMedian;
        var allowed = Math.Max(100, offMedian * .05);
        var passed = added <= allowed;
        await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
        {
            passed,
            classification = "MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS",
            pairs = 5,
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
            addedMs = added,
            allowedMs = allowed,
            observationCounts = counts,
        }, new JsonSerializerOptions { WriteIndented = true }), token);
        Assert.True(passed, "AO4 paired median overhead exceeds the approved budget.");
    }

    private static async Task<Measurement> Workload(bool enabled, CancellationToken token)
    {
        using var host = new TestHost
        {
            ObservatoryEnabled = enabled,
            RoleObservationEnabled = enabled,
            QualificationNormalLogging = true,
        };
        _ = host.Services;
        var start = Stopwatch.GetTimestamp();
        await new EngineeringEndpointTests(host).Approved_plan_becomes_saved_unverified_source_with_ledger_and_messages();
        await new VerificationScopeTests(host).Qa_and_Lead_share_the_ledger_but_cannot_read_or_cancel_each_others_reviews();
        var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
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
        return new(elapsed, fingerprints, states, rows.Length);
    }

    private sealed record Measurement(double Milliseconds, string[] SourceFingerprints, string[] LeaseStates, int Observations);
}
