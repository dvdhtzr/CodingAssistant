using System.Data.Common;
using CodingAssistant.Domain;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Location and safety rules for the v2 SQLite database (ADR V2-001 §6.4). v2 uses its own
/// file and never opens the v1 database.
/// </summary>
public sealed class SqliteDatabase
{
    public const string FileName = "codingassistant-v2.db";

    private static readonly string[] Sidecars = ["-wal", "-shm", "-journal"];

    public SqliteDatabase(string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            throw new InvalidOperationException("Private data directory is required");
        }

        Directory = Path.GetFullPath(dataDirectory);
        FilePath = Path.Combine(Directory, FileName);
        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = FilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            ForeignKeys = true,
        }.ToString();
    }

    public string Directory { get; }

    public string FilePath { get; }

    public string ConnectionString { get; }

    /// <summary>
    /// Creates the private directory and an owner-only database file before SQLite can create
    /// it with default permissions. Throws if the storage is redirected or shared.
    /// </summary>
    public void EnsurePrivateStorage()
    {
        PrivateDataDirectory.Ensure(Directory);
        if (!OperatingSystem.IsWindows() && !File.Exists(FilePath))
        {
            using var created = new FileStream(FilePath, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
        }

        ValidateFiles();
    }

    public void ValidateFiles()
    {
        PrivateDataDirectory.ValidateFile(FilePath);
        foreach (var suffix in Sidecars)
        {
            PrivateDataDirectory.ValidateFile(FilePath + suffix, sqliteSidecar: true);
        }
    }

    /// <summary>
    /// Upgrades the database at startup: copies it first when the schema will change, and removes
    /// old copies only once the upgrade succeeded. The caller must hold the data directory lease.
    /// </summary>
    /// <param name="copied">Told the copy's path before the upgrade starts.</param>
    public async Task UpgradeAsync(AppDbContext context, TimeProvider clock, Action<string> copied,
        CancellationToken cancellation)
    {
        await ClearAbandonedMigrationLockAsync(context, cancellation);
        var copy = await DatabaseBackup.BeforeMigrationAsync(this, context, clock, cancellation);
        if (copy is not null)
        {
            copied(copy);
        }

        await MigrateAsync(context, cancellation);
        if (copy is not null)
        {
            DatabaseBackup.Prune(this);
        }
    }

    /// <summary>
    /// EF Core marks a running migration with a row, and waits without limit while one exists. A
    /// process killed during an upgrade leaves its row behind, so every later start would hang.
    /// Under the data directory lease no other copy can be migrating, so any row is abandoned.
    /// </summary>
    private static async Task ClearAbandonedMigrationLockAsync(AppDbContext context, CancellationToken cancellation)
    {
        var tables = await context.Database.SqlQueryRaw<int>(
            "SELECT count(*) AS Value FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsLock'")
            .SingleAsync(cancellation);
        if (tables > 0)
        {
            await context.Database.ExecuteSqlRawAsync("DELETE FROM __EFMigrationsLock;", cancellation);
        }
    }

    /// <summary>Applies pending migrations and enables WAL. Startup uses <see cref="UpgradeAsync"/>.</summary>
    public static async Task MigrateAsync(AppDbContext context, CancellationToken cancellation)
    {
        await context.Database.MigrateAsync(cancellation);
        await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellation);
    }
}

/// <summary>
/// Re-validates storage on every connection open and sets per-connection SQLite settings.
/// Unsafe storage becomes a sanitized, retryable error for requests.
/// </summary>
internal sealed class SqliteSafetyInterceptor(SqliteDatabase database) : DbConnectionInterceptor
{
    private const string Pragmas = "PRAGMA busy_timeout=5000; PRAGMA secure_delete=ON;";

    public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData,
        InterceptionResult result)
    {
        Validate();
        return result;
    }

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
        ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        Validate();
        return ValueTask.FromResult(result);
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = connection.CreateCommand();
        command.CommandText = Pragmas;
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = Pragmas;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private void Validate()
    {
        try
        {
            database.ValidateFiles();
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            throw new DomainException(ErrorCode.PrivateDataUnavailable, exception);
        }
    }
}
