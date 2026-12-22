using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using CodingAssistant.Tests.Shared;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class DataDirectoryLeaseTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    [Fact]
    public void Only_one_holder_at_a_time_and_release_allows_the_next()
    {
        using var second = new DataDirectoryLease(db.Directory);
        using (var first = new DataDirectoryLease(db.Directory))
        {
            first.Acquire();
            first.Acquire();
            Assert.Throws<DataDirectoryInUseException>(second.Acquire);
        }

        second.Acquire();
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(Path.Combine(db.Directory, DataDirectoryLease.FileName)));
        }
    }
}

public sealed class DatabaseBackupTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ca-v2-backup-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _services;

    public DatabaseBackupTests()
    {
        _services = new ServiceCollection().AddInfrastructure(_directory).BuildServiceProvider();
        Database.EnsurePrivateStorage();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SqliteDatabase Database => _services.GetRequiredService<SqliteDatabase>();

    private string Folder => Path.Combine(_directory, DatabaseBackup.FolderName);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task A_new_or_current_database_is_not_copied()
    {
        await using var context = await ContextAsync();
        Assert.Null(await DatabaseBackup.BeforeMigrationAsync(Database, context, TimeProvider.System, Token));

        await SqliteDatabase.MigrateAsync(context, Token);
        Assert.Null(await DatabaseBackup.BeforeMigrationAsync(Database, context, TimeProvider.System, Token));
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task An_upgrade_is_preceded_by_a_complete_private_copy_of_the_old_database()
    {
        await using var context = await OldDatabaseAsync();

        var copy = await DatabaseBackup.BeforeMigrationAsync(Database, context, TimeProvider.System, Token);
        await SqliteDatabase.MigrateAsync(context, Token);

        Assert.Equal([copy!], Directory.GetFiles(Folder)); // No sidecar or partial file is left behind.
        Assert.Equal(("Kept", 1L), (await ScalarAsync(copy!, "SELECT title FROM projects"),
            await ScalarAsync(copy!, "SELECT count(*) FROM __EFMigrationsHistory")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(copy!));
        }
    }

    [Fact]
    public async Task The_copy_from_before_the_first_attempt_survives_repeated_failed_upgrades()
    {
        await using var context = await OldDatabaseAsync();
        // The last migration creates this table, so it fails after the earlier ones were applied.
        await context.Database.ExecuteSqlRawAsync("CREATE TABLE coordination_grants (id TEXT);", Token);

        var made = new List<string>();
        for (var i = 0; i < DatabaseBackup.Kept + 2; i++)
        {
            await Assert.ThrowsAsync<SqliteException>(() => UpgradeAsync(context, made.Add));
            await Task.Delay(5, Token);
        }

        Assert.Equal(DatabaseBackup.Kept + 2, made.Count);
        Assert.Equal(made, Directory.GetFiles(Folder).Order(StringComparer.Ordinal));
        Assert.Equal(1L, await ScalarAsync(made[0], "SELECT count(*) FROM __EFMigrationsHistory"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lock_left_by_a_killed_upgrade_does_not_block_startup(bool upgradePending)
    {
        await using var context = await OldDatabaseAsync();
        if (!upgradePending)
        {
            await SqliteDatabase.MigrateAsync(context, Token);
        }

        // EF Core creates the table itself when it first takes the lock.
        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO __EFMigrationsLock (Id, Timestamp) VALUES (1, '2026-12-01 00:00:00');", Token);

        var made = new List<string>();
        await UpgradeAsync(context, made.Add).WaitAsync(TestLimits.Stuck, Token);

        Assert.Empty(await context.Database.GetPendingMigrationsAsync(Token));
        Assert.Equal(upgradePending ? 1 : 0, made.Count);
        // A restored copy must not carry the lock, because older versions do not clear it.
        foreach (var copy in made)
        {
            Assert.Equal(0L, await ScalarAsync(copy, "SELECT count(*) FROM __EFMigrationsLock"));
        }
    }

    [Fact]
    public async Task Only_the_newest_copies_are_kept_after_an_upgrade_and_other_files_are_left_alone()
    {
        await using var context = await OldDatabaseAsync();
        PrivateDataDirectory.Ensure(Folder);
        var mine = Path.Combine(Folder, "my-own-copy.db");
        await File.WriteAllTextAsync(mine, "owner", Token);

        var made = new List<string>();
        for (var i = 0; i < DatabaseBackup.Kept + 1; i++)
        {
            made.Add((await DatabaseBackup.BeforeMigrationAsync(Database, context, TimeProvider.System, Token))!);
            await Task.Delay(5, Token);
        }

        await UpgradeAsync(context, made.Add);

        Assert.Equal(DatabaseBackup.Kept + 2, made.Count);
        Assert.Equal(made.TakeLast(DatabaseBackup.Kept).Append(mine).Order(StringComparer.Ordinal),
            Directory.GetFiles(Folder).Order(StringComparer.Ordinal));
    }

    private async Task<AppDbContext> ContextAsync() =>
        await _services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);

    private Task UpgradeAsync(AppDbContext context, Action<string> copied) =>
        Database.UpgradeAsync(context, TimeProvider.System, copied, Token);

    private async Task<AppDbContext> OldDatabaseAsync()
    {
        var context = await ContextAsync();
        await context.GetService<IMigrator>().MigrateAsync("InitialV0", Token);
        await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", Token);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO projects (id, title, objective, created_utc, revision)
            VALUES ('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', 'Kept', 'Objective', '2026-12-01T00:00:00.0000000Z', 1);
            """, Token);
        return context;
    }

    private static async Task<object?> ScalarAsync(string path, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(Token);
    }
}
