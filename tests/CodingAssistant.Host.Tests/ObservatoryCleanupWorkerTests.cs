using System.Security.Cryptography;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Host.Activity;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

public sealed class ObservatoryCleanupWorkerTests
{
    [Fact]
    public async Task Hosted_cleanup_restarts_with_bounded_batches_and_preserves_authoritative_records()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var directory = Path.Combine(Path.GetTempPath(), "ca-v2-cleanup-" + Guid.NewGuid().ToString("N"));
        var now = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        var clock = new FixtureClock(now);
        var key = RandomNumberGenerator.GetBytes(32);
        string[] freshIds = [];
        var activityCount = 0;
        try
        {
            using (var seed = TestHost.Open(directory, retainDataDirectory: true))
            {
                var first = (await seed.SeedProjectAsync()).Id;
                var second = (await seed.SeedProjectAsync("Second project")).Id;
                Assert.Null(seed.Services.GetService<IObservatoryRetention>());
                Assert.DoesNotContain(seed.Services.GetServices<IHostedService>(), service => service is ObservatoryCleanupWorker);
                var contexts = seed.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                var store = new EfObservatoryCaptureStore(contexts, clock);
                foreach (var project in new[] { first, second })
                {
                    var policy = await store.ReadPolicyAsync(project, cancellation);
                    await store.ChangePolicyAsync(project, 0, RecordingLevel.Detailed,
                        policy.ConfirmationFor(RecordingLevel.Detailed), true, cancellation);
                }

                await using var db = await contexts.CreateDbContextAsync(cancellation);
                var fresh = new List<string>();
                for (var i = 0; i < 129; i++)
                {
                    Add(i % 2 == 0 ? first : second, now.AddDays(-31));
                }

                for (var i = 0; i < 5; i++)
                {
                    Add(first, now.AddDays(-8));
                }

                fresh.Add(Add(first, now));
                fresh.Add(Add(second, now));
                freshIds = fresh.ToArray();
                await db.SaveChangesAsync(cancellation);
                activityCount = await db.ActivityEvents.CountAsync(cancellation);

                // Abort the second delete after the first has executed. The whole batch must roll back.
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER fixture_cleanup_failure BEFORE DELETE ON observatory_capture_metadata
                    BEGIN SELECT RAISE(ABORT, 'fixture storage write unavailable'); END;
                    """, cancellation);

                string Add(ProjectId project, DateTimeOffset created)
                {
                    byte[] bytes = [1, 2, 3, 4];
                    var identity = new CaptureIdentity(project, HexId.New(), HexId.New(), 1, null, 1,
                        RecordingLevel.Detailed, CaptureClassification.Context, created, created.AddDays(7), true, false, bytes.Length);
                    db.ObservatoryCaptures.Add(new ObservatoryCaptureRow(identity, ObservatoryCaptureCipher.Encrypt(identity, bytes, key)));
                    db.ObservatoryCaptureMetadata.Add(new ObservatoryCaptureMetadataRow(identity));
                    return identity.CaptureId;
                }
            }

            // A real restarted host, with fixture-only hosted worker registration, encounters the durable failure.
            var failed = new ProbeRetention();
            using (var host = OpenWithWorker(failed))
            {
                using var client = host.CreateAuthenticatedClient();
                Assert.False(await failed.FirstSucceeded.Task.WaitAsync(TestLimits.Stuck, cancellation));
                var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                await using var db = await contexts.CreateDbContextAsync(cancellation);
                Assert.Equal(136, await db.ObservatoryCaptures.CountAsync(cancellation));
                Assert.Equal(136, await db.ObservatoryCaptureMetadata.CountAsync(cancellation));
                Assert.Equal(activityCount, await db.ActivityEvents.CountAsync(cancellation));
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fixture_cleanup_failure;", cancellation);
                Assert.Equal(1, failed.Calls);
            }

            // Restart repeatedly rather than accelerating the production interval.
            // The same durable data directory is reopened each time.
            await VerifyRestartAsync(64, 64, 72, 72, true);
            await VerifyRestartAsync(64, 64, 8, 8, true);
            await VerifyRestartAsync(6, 1, 2, 7, false);
            await VerifyRestartAsync(0, 0, 2, 7, false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        TestHost OpenWithWorker(ProbeRetention probe) => TestHost.Open(directory, retainDataDirectory: true,
            qualificationServices: services =>
            {
                services.AddSingleton<IObservatoryRetention>(provider =>
                {
                    probe.Inner = new EfObservatoryRetention(provider.GetRequiredService<IDbContextFactory<AppDbContext>>(), clock);
                    return probe;
                });
                services.AddHostedService<ObservatoryCleanupWorker>();
            });

        async Task VerifyRestartAsync(int contentRemoved, int metadataRemoved, int bodies, int headers, bool hasMore)
        {
            var probe = new ProbeRetention();
            using var host = OpenWithWorker(probe);
            using var client = host.CreateAuthenticatedClient();
            Assert.True(await probe.FirstSucceeded.Task.WaitAsync(TestLimits.Stuck, cancellation));
            Assert.Equal(new DiagnosticCleanupResult(contentRemoved, metadataRemoved, hasMore), probe.FirstResult);
            var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await contexts.CreateDbContextAsync(cancellation);
            Assert.Equal(bodies, await db.ObservatoryCaptures.CountAsync(cancellation));
            Assert.Equal(headers, await db.ObservatoryCaptureMetadata.CountAsync(cancellation));
            Assert.Equal(2, await db.Projects.CountAsync(cancellation));
            Assert.Equal(2, await db.ObservatoryPolicies.CountAsync(row => row.Revision == 1 && row.Level == RecordingLevel.Detailed, cancellation));
            Assert.Equal(activityCount, await db.ActivityEvents.CountAsync(cancellation));
            foreach (var id in freshIds)
            {
                Assert.True(await db.ObservatoryCaptures.AnyAsync(row => row.Id == id, cancellation));
                Assert.True(await db.ObservatoryCaptureMetadata.AnyAsync(row => row.Id == id, cancellation));
            }

            Assert.Equal(1, probe.Calls);
        }
    }

    [Fact]
    public async Task Worker_bounds_cooperative_timeout_recovers_from_failure_and_stops_without_overlapping_batches()
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var logs = new CapturedLogs();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(logs));
        var retention = new DelayedRetention();
        using var worker = new ObservatoryCleanupWorker(retention, factory.CreateLogger<ObservatoryCleanupWorker>(),
            TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(100));
        await worker.StartAsync(cancellation);
        try
        {
            await retention.ThirdStarted.Task.WaitAsync(TestLimits.Stuck, cancellation);
            // The third fixture operation holds until explicitly released, even if its
            // cooperative budget expires. Shutdown must not create a fourth batch.
            Assert.Equal(3, retention.Calls);
            Assert.Equal(1, retention.MaxActive);
            Assert.True(retention.FirstCancelled);
            Assert.Equal(2, logs.Entries.Count(entry => entry.Contains("Optional Observatory cleanup unavailable: ", StringComparison.Ordinal)));
            Assert.DoesNotContain(logs.Entries, entry => entry.Contains("fixture-private-canary", StringComparison.Ordinal));
        }
        finally
        {
            var stopped = worker.StopAsync(cancellation);
            retention.ReleaseThird.TrySetResult();
            await stopped;
        }

        Assert.Equal(0, retention.Active);
        Assert.Equal(3, retention.Calls);
        Assert.Equal(1, retention.MaxActive);
    }

    private sealed class FixtureClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class ProbeRetention : IObservatoryRetention
    {
        public IObservatoryRetention Inner { get; set; } = null!;

        public TaskCompletionSource<bool> FirstSucceeded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public DiagnosticCleanupResult? FirstResult { get; private set; }

        public int Calls { get; private set; }

        public async Task<DiagnosticCleanupResult> CleanupAsync(CancellationToken cancellation)
        {
            Calls++;
            try
            {
                var result = await Inner.CleanupAsync(cancellation);
                FirstResult ??= result;
                FirstSucceeded.TrySetResult(true);
                return result;
            }
            catch
            {
                FirstSucceeded.TrySetResult(false);
                throw;
            }
        }

        public Task<DiagnosticPurgeResult> PurgeAsync(ProjectId project, long expectedRevision, string confirmation,
            Func<bool> stillAuthorized, CancellationToken cancellation) => throw new NotSupportedException();
    }

    private sealed class DelayedRetention : IObservatoryRetention
    {
        public TaskCompletionSource ThirdStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseThird { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Calls { get; private set; }

        public int Active { get; private set; }

        public int MaxActive { get; private set; }

        public bool FirstCancelled { get; private set; }

        public async Task<DiagnosticCleanupResult> CleanupAsync(CancellationToken cancellation)
        {
            var call = ++Calls;
            Active++;
            MaxActive = Math.Max(MaxActive, Active);
            try
            {
                if (call == 1)
                {
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
                    }
                    finally
                    {
                        FirstCancelled = cancellation.IsCancellationRequested;
                    }
                }

                if (call == 2)
                {
                    throw new IOException("fixture-private-canary");
                }

                ThirdStarted.TrySetResult();
                await ReleaseThird.Task;
                cancellation.ThrowIfCancellationRequested();
                return new DiagnosticCleanupResult(0, 0, false);
            }
            finally
            {
                Active--;
            }
        }

        public Task<DiagnosticPurgeResult> PurgeAsync(ProjectId project, long expectedRevision, string confirmation,
            Func<bool> stillAuthorized, CancellationToken cancellation) => throw new NotSupportedException();
    }
}
