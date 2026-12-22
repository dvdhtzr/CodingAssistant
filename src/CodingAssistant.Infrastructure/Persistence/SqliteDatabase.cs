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

    /// <summary>Applies pending migrations and enables WAL. Call at startup, before serving requests.</summary>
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
