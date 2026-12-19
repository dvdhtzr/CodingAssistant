using System.Security.Cryptography;
using System.Text;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class ObservatoryCapturePersistenceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Encrypted_rows_round_trip_and_revocation_denies_old_revision()
    {
        await using var database = new TestDatabase();
        await database.InitializeAsync();
        var project = await AddProjectAsync(database);
        var other = await AddProjectAsync(database);
        var clock = new FixtureClock();
        var store = new EfObservatoryCaptureStore(database.Contexts, clock);
        var current = await store.ReadPolicyAsync(project, Token);
        Assert.Equal(RecordingLevel.Operational, current.Level);
        Assert.Equal(0, current.Revision);
        await Assert.ThrowsAsync<DomainException>(() => store.ChangePolicyAsync(project, 0, RecordingLevel.Detailed,
            current.ConfirmationFor(RecordingLevel.Detailed), false, Token));
        var policy = await store.ChangePolicyAsync(project, 0, RecordingLevel.Detailed,
            current.ConfirmationFor(RecordingLevel.Detailed), true, Token);
        var bytes = Encoding.UTF8.GetBytes("synthetic encrypted storage canary");
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            var identity = Identity(policy, clock.GetUtcNow(), bytes.Length);
            var envelope = ObservatoryCaptureCipher.Encrypt(identity, bytes, key);
            Assert.False(await store.AppendAsync(identity, envelope, false, Token));
            Assert.True(await store.AppendAsync(identity, envelope, true, Token));
            var reopened = new EfObservatoryCaptureStore(database.Contexts, clock);
            Assert.Equal(policy, await reopened.ReadPolicyAsync(project, Token));
            Assert.Null(await reopened.ReadEnvelopeAsync(other, identity.CaptureId, true, Token));
            Assert.Null(await reopened.ReadEnvelopeAsync(project, identity.CaptureId, false, Token));
            var row = await reopened.ReadEnvelopeAsync(project, identity.CaptureId, true, Token);
            Assert.NotNull(row);
            Assert.Equal(identity, row.Identity());
            Assert.False(row.Ciphertext.SequenceEqual(bytes));
            var clear = ObservatoryCaptureCipher.Decrypt(row.Identity(), row.Envelope(), key);
            try
            {
                Assert.Equal(bytes, clear);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(clear);
            }

            var revoked = await reopened.ChangePolicyAsync(project, 1, RecordingLevel.Operational,
                policy.ConfirmationFor(RecordingLevel.Operational), false, Token);
            Assert.Equal(2, revoked.Revision);
            Assert.Null(await store.ReadEnvelopeAsync(project, identity.CaptureId, true, Token));
            var stale = identity with { CaptureId = HexId.New() };
            Assert.False(await store.AppendAsync(stale, ObservatoryCaptureCipher.Encrypt(stale, bytes, key), true, Token));
            await using var db = await database.Contexts.CreateDbContextAsync(Token);
            Assert.Equal(1, await db.ObservatoryCaptures.CountAsync(Token)); // Revocation is not purge.
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    [Fact]
    public async Task Quota_counts_retained_envelopes_and_expiry_denies_readback()
    {
        await using var database = new TestDatabase();
        await database.InitializeAsync();
        var project = await AddProjectAsync(database);
        var other = await AddProjectAsync(database);
        var clock = new FixtureClock();
        // 4 content bytes + 28 authenticated envelope bytes + two 512-byte metadata charges.
        // Small fixture limits exercise the same admission arithmetic without allocating hundreds of MiB.
        var store = new EfObservatoryCaptureStore(database.Contexts, clock, 32, 2 * (32 + 2 * ObservatoryQuota.MetadataRowBytes));
        var firstPolicy = await ConsentAsync(store, project);
        var otherPolicy = await ConsentAsync(store, other);
        var key = RandomNumberGenerator.GetBytes(32);
        byte[] bytes = [1, 2, 3, 4];
        try
        {
            var first = Identity(firstPolicy, clock.GetUtcNow(), bytes.Length);
            var competing = Identity(firstPolicy, clock.GetUtcNow(), bytes.Length);
            var results = await Task.WhenAll(
                Task.Run(() => store.AppendAsync(first, ObservatoryCaptureCipher.Encrypt(first, bytes, key), true, Token), Token),
                Task.Run(() => store.AppendAsync(competing, ObservatoryCaptureCipher.Encrypt(competing, bytes, key), true, Token), Token));
            Assert.Single(results, accepted => accepted);
            var accepted = results[0] ? first : competing;
            var second = Identity(otherPolicy, clock.GetUtcNow(), bytes.Length);
            Assert.True(await store.AppendAsync(second, ObservatoryCaptureCipher.Encrypt(second, bytes, key), true, Token));
            var thirdProject = await AddProjectAsync(database);
            var thirdPolicy = await ConsentAsync(store, thirdProject);
            var third = Identity(thirdPolicy, clock.GetUtcNow(), bytes.Length);
            Assert.False(await store.AppendAsync(third, ObservatoryCaptureCipher.Encrypt(third, bytes, key), true, Token));
            clock.Now = clock.Now.AddDays(7);
            Assert.Null(await store.ReadEnvelopeAsync(project, accepted.CaptureId, true, Token));
            Assert.Null(await store.ReadEnvelopeAsync(other, second.CaptureId, true, Token));
            var fresh = Identity(thirdPolicy, clock.GetUtcNow(), bytes.Length);
            Assert.False(await store.AppendAsync(fresh, ObservatoryCaptureCipher.Encrypt(fresh, bytes, key), true, Token));
            await using var db = await database.Contexts.CreateDbContextAsync(Token);
            Assert.Equal(2, await db.ObservatoryCaptures.CountAsync(Token));
            var removed = await new EfObservatoryRetention(database.Contexts, clock).CleanupAsync(Token);
            Assert.Equal(2, removed.ContentRemoved);
            Assert.Equal(0, removed.MetadataRemoved);
            Assert.True(await store.AppendAsync(fresh, ObservatoryCaptureCipher.Encrypt(fresh, bytes, key), true, Token));
            var another = Identity(firstPolicy, clock.GetUtcNow(), bytes.Length);
            Assert.False(await store.AppendAsync(another, ObservatoryCaptureCipher.Encrypt(another, bytes, key), true, Token));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    [Fact]
    public async Task Optional_metadata_survives_content_expiry_and_counts_until_bounded_cleanup()
    {
        await using var database = new TestDatabase();
        await database.InitializeAsync();
        var project = await AddProjectAsync(database);
        var other = await AddProjectAsync(database);
        var clock = new FixtureClock();
        var store = new EfObservatoryCaptureStore(database.Contexts, clock, 100,
            3 * (32 + 2 * ObservatoryQuota.MetadataRowBytes), 2 * ObservatoryQuota.MetadataRowBytes);
        var policy = await ConsentAsync(store, project);
        var otherPolicy = await ConsentAsync(store, other);
        var key = RandomNumberGenerator.GetBytes(32);
        byte[] bytes = [1, 2, 3, 4];
        try
        {
            var first = Identity(policy, clock.GetUtcNow(), bytes.Length);
            var second = Identity(otherPolicy, clock.GetUtcNow(), bytes.Length);
            Assert.True(await store.AppendAsync(first, ObservatoryCaptureCipher.Encrypt(first, bytes, key), true, Token));
            Assert.True(await store.AppendAsync(second, ObservatoryCaptureCipher.Encrypt(second, bytes, key), true, Token));
            var extra = Identity(policy, clock.GetUtcNow(), bytes.Length);
            Assert.False(await store.AppendAsync(extra, ObservatoryCaptureCipher.Encrypt(extra, bytes, key), true, Token));

            clock.Now = clock.Now.AddDays(7);
            Assert.Null(await store.ReadEnvelopeAsync(project, first.CaptureId, true, Token));
            // Recreate the lifecycle store to model restart of bounded maintenance.
            var retention = new EfObservatoryRetention(database.Contexts, clock, 1);
            var one = await retention.CleanupAsync(Token);
            Assert.Equal(1, one.ContentRemoved);
            Assert.Equal(0, one.MetadataRemoved);
            Assert.True(one.HasMore);
            var two = await new EfObservatoryRetention(database.Contexts, clock, 1).CleanupAsync(Token);
            Assert.Equal(1, two.ContentRemoved);
            Assert.False(two.HasMore);
            await using (var db = await database.Contexts.CreateDbContextAsync(Token))
            {
                Assert.Empty(await db.ObservatoryCaptures.ToListAsync(Token));
                Assert.Equal(2, await db.ObservatoryCaptureMetadata.CountAsync(Token));
                Assert.Equal(2, await db.ActivityEvents.CountAsync(e => e.Kind == "ObservatoryRecordingPolicyChanged", Token));
            }

            var fresh = Identity(policy, clock.GetUtcNow(), bytes.Length);
            // Independent metadata still consumes project quota after body deletion.
            Assert.False(await store.AppendAsync(fresh, ObservatoryCaptureCipher.Encrypt(fresh, bytes, key), true, Token));
            clock.Now = clock.Now.AddDays(23);
            Assert.Equal(1, (await retention.CleanupAsync(Token)).MetadataRemoved);
            Assert.Equal(1, (await retention.CleanupAsync(Token)).MetadataRemoved);
            var empty = await retention.CleanupAsync(Token);
            Assert.Equal(0, empty.ContentRemoved);
            Assert.Equal(0, empty.MetadataRemoved);
            Assert.False(empty.HasMore);
            fresh = Identity(policy, clock.GetUtcNow(), bytes.Length);
            Assert.True(await store.AppendAsync(fresh, ObservatoryCaptureCipher.Encrypt(fresh, bytes, key), true, Token));
            await using var remaining = await database.Contexts.CreateDbContextAsync(Token);
            Assert.Equal(1, await remaining.ObservatoryCaptures.CountAsync(Token));
            Assert.Equal(1, await remaining.ObservatoryCaptureMetadata.CountAsync(Token));
            Assert.Equal(2, await remaining.ActivityEvents.CountAsync(e => e.Kind == "ObservatoryRecordingPolicyChanged", Token));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    [Fact]
    public async Task Concurrent_consent_updates_cannot_reuse_a_revision()
    {
        await using var database = new TestDatabase();
        await database.InitializeAsync();
        var project = await AddProjectAsync(database);
        var store = new EfObservatoryCaptureStore(database.Contexts, new FixtureClock());
        var current = await store.ReadPolicyAsync(project, Token);
        async Task<bool> ChangeAsync()
        {
            try
            {
                await store.ChangePolicyAsync(project, 0, RecordingLevel.Detailed,
                    current.ConfirmationFor(RecordingLevel.Detailed), true, Token);
                return true;
            }
            catch (DomainException error) when (error.Error == ErrorCode.StaleRevision)
            {
                return false;
            }
        }

        var outcomes = await Task.WhenAll(Task.Run(ChangeAsync, Token), Task.Run(ChangeAsync, Token));
        Assert.Single(outcomes, accepted => accepted);
        Assert.Equal(1, (await store.ReadPolicyAsync(project, Token)).Revision);
    }

    [Fact]
    public async Task SQLite_page_exhaustion_and_cancelled_admission_leave_no_partial_capture()
    {
        await using var database = new TestDatabase();
        await database.InitializeAsync();
        var project = await AddProjectAsync(database);
        var clock = new FixtureClock();
        var normal = new EfObservatoryCaptureStore(database.Contexts, clock);
        var policy = await ConsentAsync(normal, project);
        var bytes = RandomNumberGenerator.GetBytes(CaptureLimits.MaxCaptureBytes);
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            var identity = Identity(policy, clock.GetUtcNow(), bytes.Length);
            var envelope = ObservatoryCaptureCipher.Encrypt(identity, bytes, key);
            // Constrain only a dedicated connection to the disposable test database.
            // SQLite itself reports SQLITE_FULL; no OS volume is filled.
            await using (var connection = new SqliteConnection(new SqliteDatabase(database.Directory).ConnectionString))
            {
                await connection.OpenAsync(Token);
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA page_count;";
                var pages = Convert.ToInt64(await command.ExecuteScalarAsync(Token));
                command.CommandText = FormattableString.Invariant($"PRAGMA max_page_count={pages};");
                Assert.Equal(pages, Convert.ToInt64(await command.ExecuteScalarAsync(Token)));
                var limited = new EfObservatoryCaptureStore(new SharedConnectionContexts(connection), clock);
                var failure = await Assert.ThrowsAnyAsync<Exception>(() => limited.AppendAsync(identity, envelope, true, Token));
                Exception? cause = failure;
                while (cause is not null && cause is not SqliteException)
                {
                    cause = cause.InnerException;
                }

                Assert.Equal(13, Assert.IsType<SqliteException>(cause).SqliteErrorCode);
            }

            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => normal.AppendAsync(identity, envelope, true, cancelled.Token));
            }

            await using (var db = await database.Contexts.CreateDbContextAsync(Token))
            {
                Assert.Empty(await db.ObservatoryCaptures.ToListAsync(Token));
                Assert.Empty(await db.ObservatoryCaptureMetadata.ToListAsync(Token));
                Assert.Single(await db.ActivityEvents.Where(row => row.Kind == "ObservatoryRecordingPolicyChanged").ToListAsync(Token));
            }

            // The normal connection can resume admission; neither a failed attempt nor a
            // cancelled attempt reserves quota or mutates consent.
            Assert.Equal(policy, await normal.ReadPolicyAsync(project, Token));
            var fresh = Identity(policy, clock.GetUtcNow(), 4);
            Assert.True(await normal.AppendAsync(fresh, ObservatoryCaptureCipher.Encrypt(fresh, bytes.AsSpan(0, 4), key), true, Token));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private sealed class SharedConnectionContexts(SqliteConnection connection) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
    }

    private static async Task<ProjectId> AddProjectAsync(TestDatabase database)
    {
        var project = Project.Create(HexId.New(), "Protected fixture", "Synthetic objective", DateTimeOffset.UtcNow);
        await using var db = await database.Contexts.CreateDbContextAsync(Token);
        db.Projects.Add(project);
        await db.SaveChangesAsync(Token);
        return project.Id;
    }

    private static async Task<RecordingPolicy> ConsentAsync(EfObservatoryCaptureStore store, ProjectId project)
    {
        var policy = await store.ReadPolicyAsync(project, Token);
        return await store.ChangePolicyAsync(project, policy.Revision, RecordingLevel.Detailed,
            policy.ConfirmationFor(RecordingLevel.Detailed), true, Token);
    }

    private static CaptureIdentity Identity(RecordingPolicy policy, DateTimeOffset now, int bytes) =>
        new(policy.ProjectId, HexId.New(), HexId.New(), 1, null, policy.Revision, policy.Level,
            CaptureClassification.Context, now, now.AddDays(7), true, false, bytes);

    private sealed class FixtureClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
