using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Host.Activity;
using CodingAssistant.Host.Configuration;
using CodingAssistant.Host.Security;
using CodingAssistant.Infrastructure;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Host.Composition;

/// <summary>The composition root: every v2 service is registered here, once.</summary>
public static class CodingAssistantServices
{
    public static IServiceCollection AddCodingAssistant(this IServiceCollection services, CodingAssistantOptions options)
    {
        var ownerToken = new OwnerToken(options.OwnerToken);
        services.AddSingleton(options);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(ownerToken);
        services.AddSingleton(provider => new BrowserSessions(ownerToken.Key, provider.GetRequiredService<TimeProvider>()));

        services.AddInfrastructure(options.DataDirectory);

        services.AddSingleton(new JobRunnerOptions());
        services.AddSingleton<JobRunner>();
        services.AddSingleton<IJobQueue>(provider => provider.GetRequiredService<JobRunner>());
        services.AddHostedService<JobRunnerService>();

        services.AddSingleton<IActivityNotifier, SignalRActivityNotifier>();
        services.AddSignalR(hub =>
        {
            hub.EnableDetailedErrors = false;
            hub.MaximumReceiveMessageSize = 4 * 1024;
            hub.MaximumParallelInvocationsPerClient = 2;
        });

        services.AddOpenApi();
        return services;
    }

    /// <summary>
    /// Prepares private storage, applies migrations and marks interrupted jobs. Runs before the
    /// listener opens, so unsafe storage or a failed migration stops startup.
    /// </summary>
    public static async Task InitializeCodingAssistantAsync(this WebApplication app, CancellationToken cancellation)
    {
        var database = app.Services.GetRequiredService<SqliteDatabase>();
        database.EnsurePrivateStorage();
        var contexts = app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var context = await contexts.CreateDbContextAsync(cancellation))
        {
            await SqliteDatabase.MigrateAsync(context, cancellation);
        }

        await app.Services.GetRequiredService<JobRunner>().RecoverAsync(cancellation);
    }
}

/// <summary>Runs the job runner for the lifetime of the host.</summary>
internal sealed class JobRunnerService(JobRunner runner) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => runner.RunAsync(stoppingToken);
}
