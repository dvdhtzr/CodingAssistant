using System.Globalization;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Copies the database before a schema upgrade, so a failed or unwanted upgrade can be undone
/// (docs/PRIVACY_AND_RETENTION.md). The copy is complete and checked before any migration runs;
/// if it cannot be made, startup stops with the database unchanged.
/// </summary>
public static class DatabaseBackup
{
    public const string FolderName = "backups";

    /// <summary>Copies kept after a successful upgrade. Older ones made by this class are deleted.</summary>
    public const int Kept = 3;

    private const string Prefix = "codingassistant-v2-";
    private const string Suffix = ".db";

    /// <returns>The new copy's path, or null when the database is new or already current.</returns>
    public static async Task<string?> BeforeMigrationAsync(SqliteDatabase database, AppDbContext context,
        TimeProvider clock, CancellationToken cancellation)
    {
        if (!(await context.Database.GetAppliedMigrationsAsync(cancellation)).Any() ||
            !(await context.Database.GetPendingMigrationsAsync(cancellation)).Any())
        {
            return null;
        }

        var folder = Path.Combine(database.Directory, FolderName);
        PrivateDataDirectory.Ensure(folder);
        var stamp = clock.GetUtcNow().UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);
        var target = Path.Combine(folder, Prefix + stamp + Suffix);
        var partial = target + ".partial";
        try
        {
            await CopyAsync(database, partial, cancellation);
            File.Move(partial, target);
        }
        finally
        {
            File.Delete(partial);
        }

        return target;
    }

    /// <summary>
    /// Deletes all but the newest copies. Call only after the upgrade succeeded: while it keeps
    /// failing, an older copy may be the only one from before the first attempt.
    /// </summary>
    public static void Prune(SqliteDatabase database)
    {
        // Only names this class writes are pruned; the timestamp sorts oldest first.
        foreach (var old in Directory.GetFiles(Path.Combine(database.Directory, FolderName), Prefix + "*" + Suffix)
            .Order(StringComparer.Ordinal).SkipLast(Kept))
        {
            File.Delete(old);
        }
    }

    private static async Task CopyAsync(SqliteDatabase database, string path, CancellationToken cancellation)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using (new FileStream(path, options))
        {
            // Created owner-only first, because SQLite would use default permissions.
        }

        await using var source = new SqliteConnection(database.ConnectionString);
        await using var copy = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString());
        await source.OpenAsync(cancellation);
        await copy.OpenAsync(cancellation);
        source.BackupDatabase(copy);

        await using var command = copy.CreateCommand();
        // Leaves WAL mode, so the copy is one complete file with no sidecars.
        command.CommandText = "PRAGMA journal_mode=DELETE;";
        await command.ExecuteScalarAsync(cancellation);
        command.CommandText = "PRAGMA quick_check(1);";
        if (await command.ExecuteScalarAsync(cancellation) is not "ok")
        {
            throw new InvalidOperationException("The database copy made before the upgrade failed its integrity check. Nothing was upgraded.");
        }
    }
}
