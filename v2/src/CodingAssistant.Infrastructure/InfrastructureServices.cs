using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Infrastructure;

public static class InfrastructureServices
{
    /// <summary>Registers the v2 database and the repositories that own its tables.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string dataDirectory)
    {
        var database = new SqliteDatabase(dataDirectory);
        services.AddSingleton(database);
        services.AddDbContextFactory<AppDbContext>(options => Configure(options, database));
        services.AddSingleton<IJobStore, EfJobStore>();
        services.AddSingleton<IActivityReader, EfActivityReader>();
        return services;
    }

    internal static void Configure(DbContextOptionsBuilder options, SqliteDatabase database) =>
        options.UseSqlite(database.ConnectionString).AddInterceptors(new SqliteSafetyInterceptor(database));
}

/// <summary>Used only by <c>dotnet ef</c> to create migrations; never at run time.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite("Data Source=design-time.db")
            .Options;
        return new AppDbContext(options);
    }
}
