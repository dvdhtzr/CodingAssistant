using CodingAssistant.Infrastructure;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Host.Tests;

/// <summary>
/// An empty database with every migration applied, built once per test run. Applying all migrations again
/// for each of several hundred hosts was a large share of the test time.
/// </summary>
internal static class PreparedDatabase
{
    private static readonly Lazy<byte[]> Content = new(Build);

    /// <summary>Puts the prepared database into a data directory that does not exist yet, through the product's own private storage.</summary>
    public static void WriteTo(string dataDirectory)
    {
        var database = new SqliteDatabase(dataDirectory);
        database.EnsurePrivateStorage();
        using var file = new FileStream(database.FilePath, FileMode.OpenOrCreate, FileAccess.Write);
        file.Write(Content.Value);
    }

    private static byte[] Build()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ca-v2-prepared-" + Guid.NewGuid().ToString("N"));
        var database = new SqliteDatabase(directory);
        database.EnsurePrivateStorage();
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>();
            InfrastructureServices.Configure(options, database);
            using (var context = new AppDbContext(options.Options))
            {
                // Closing the only connection also folds the write-ahead log into the file.
                SqliteDatabase.MigrateAsync(context, CancellationToken.None).GetAwaiter().GetResult();
            }

            return File.ReadAllBytes(database.FilePath);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
