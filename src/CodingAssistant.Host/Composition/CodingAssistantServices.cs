using CodingAssistant.Agents;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Capabilities;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.CoordinationWorkflows;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Application.Review;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Host.Activity;
using CodingAssistant.Host.Configuration;
using CodingAssistant.Host.Security;
using CodingAssistant.Infrastructure;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using CodingAssistant.NativePilot;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CodingAssistant.Host.Composition;

/// <summary>The composition root: every v2 service is registered here, once.</summary>
public static partial class CodingAssistantServices
{
    /// <summary>
    /// On Windows, an empty owner token means "use the DPAPI-protected token in the data directory",
    /// created on first start (as in v1). Elsewhere the token must be configured explicitly.
    /// </summary>
    public static CodingAssistantOptions ResolveOwnerToken(this CodingAssistantOptions options)
    {
        if (string.IsNullOrEmpty(options.OwnerToken) && OperatingSystem.IsWindows() &&
            !string.IsNullOrWhiteSpace(options.DataDirectory))
        {
            options.OwnerToken = WindowsOwnerTokenStore.GetOrCreate(options.DataDirectory);
        }

        return options;
    }

    public static IServiceCollection AddCodingAssistant(this IServiceCollection services, CodingAssistantOptions options)
    {
        // Defense in depth for direct composition callers: G2 qualification/activation is still closed.
        if (options.InitialEngineerStreamingEnabled || options.InitialEngineerNativeAtlasEnabled)
        {
            throw new InvalidOperationException("Initial engineer protocol activation is not yet qualified for production.");
        }

        if (options.McpFixtureEnabled && (options.McpFixturePort is < 1024 or > 65535 ||
            options.McpFixturePort == options.Port || options.McpFixturePort == 11434))
        {
            throw new InvalidOperationException("MCP fixture requires a distinct explicitly configured loopback port.");
        }

        var ownerToken = new OwnerToken(options.OwnerToken);
        services.AddSingleton(options);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(ownerToken);
        services.AddSingleton(provider => new BrowserSessions(ownerToken.Key, provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<HttpActivityLedger>();

        services.AddInfrastructure(options.DataDirectory);
        services.AddApplication(options.Models, new InferenceSchedulerOptions
        {
            Capacity = options.InferenceCapacity,
            WaitTimeout = options.InferenceQueueTimeout,
        }, new JobRunnerOptions());
        services.AddAgents(new OllamaTransportOptions { RequestTimeout = TimeSpan.FromMinutes(options.ModelTimeoutMinutes) });

        // Always registered, and refusing every call until the owner enables fetching, so the endpoints
        // answer with that refusal instead of failing to resolve a service.
        services.AddDocumentationFetcher(options.DocumentationFetchEnabled);
        if (options.McpFixtureEnabled)
        {
            services.AddSingleton(new McpFixtureOptions(options.McpFixturePort));
            services.AddMcpFixtureTransport();
            services.AddSingleton<McpFixtureService>();
        }

        if (options.ObservatoryEnabled)
        {
            services.AddSingleton<OperationalTrace>();
            services.AddSingleton<LiveInferenceSnapshots>();
            if (options.ObservatoryRoleCoverageEnabled)
            {
                services.AddSingleton<RoleObservationCoverage>();
            }

            if (options.ObservatoryProtectedCaptureEnabled && OperatingSystem.IsWindows())
            {
                services.AddProtectedObservatory(() => [options.OwnerToken]);
                services.AddHostedService<ObservatoryCleanupWorker>();
            }
        }

        services.AddCodeAtlas();
        services.AddNativePilotEvidence();

        if (options.M1Linux?.IsComplete() == true)
        {
            services.Replace(ServiceDescriptor.Singleton<IM1PreviewSource>(new M1LinuxPreviewSource(options.M1Linux)));
        }

        services.AddHostedService<JobRunnerService>();
        services.AddHostedService<CoordinationExpiryWorker>();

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
    /// Prepares private storage, refuses a second running copy, copies the database before an
    /// upgrade, applies migrations, and marks jobs and inference leases left
    /// unfinished by a previous process as Interrupted, along with any engineering run still marked running. Runs before the listener opens, so unsafe
    /// storage or a failed migration stops startup.
    /// </summary>
    public static async Task InitializeCodingAssistantAsync(this WebApplication app, CancellationToken cancellation)
    {
        var database = app.Services.GetRequiredService<SqliteDatabase>();
        database.EnsurePrivateStorage();
        var lease = app.Services.GetRequiredService<DataDirectoryLease>();
        lease.Acquire(); // Before anything below changes data that another copy is using.
        try
        {
            await PrepareAsync(app, database, cancellation);
        }
        catch
        {
            lease.Dispose(); // Startup failed; do not hold the directory until the process ends.
            throw;
        }
    }

    private static async Task PrepareAsync(WebApplication app, SqliteDatabase database, CancellationToken cancellation)
    {
        var contexts = app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var context = await contexts.CreateDbContextAsync(cancellation))
        {
            await database.UpgradeAsync(context, app.Services.GetRequiredService<TimeProvider>(),
                copy => LogBackedUp(app.Logger, Path.GetFileName(copy)), cancellation);
        }

        await app.Services.GetRequiredService<JobRunner>().RecoverAsync(cancellation);
        await app.Services.GetRequiredService<ICoordinationPlanningLifecycleStore>().RecoverAsync(cancellation);
        await app.Services.GetRequiredService<InferenceGate>().RecoverAsync(cancellation);
        await app.Services.GetRequiredService<IKnowledgeIndexStore>().RecoverAsync(cancellation);
        await app.Services.GetRequiredService<IMcpFixtureGrantStore>().RecoverAsync(cancellation);
        await app.Services.GetRequiredService<EngineeringService>().RecoverAsync(cancellation);
        await app.Services.GetRequiredService<LeadReviewService>().RecoverAsync(cancellation);
        await app.Services.GetRequiredService<ICollaborationStore>().RecoverAsync(cancellation);
        await app.Services.GetRequiredService<M1IntentService>().RecoverInterruptedAsync(cancellation);
        await app.Services.GetRequiredService<ISourceSmokeEvidenceStore>().RecoverAsync(cancellation);
        await app.Services.GetRequiredService<WebTestService>().RecoverAsync(cancellation);
        await app.Services.GetRequiredService<RepositoryRunService>().RecoverAsync(cancellation);
        await app.Services.RecoverNativePilotAsync(cancellation);
        await app.Services.GetRequiredService<Application.Drafts.DraftService>().RecoverAsync(cancellation);
        await app.Services.GetRequiredService<Application.Atlas.ProjectGuideService>().RecoverAsync(cancellation);
        await app.Services.GetRequiredService<Application.Changes.ProjectChangeService>().RecoverAsync(cancellation);
        await app.Services.GetRequiredService<Application.Reviews.ProjectReviewService>().RecoverAsync(cancellation);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Copied the database to backups/{FileName} before upgrading it")]
    private static partial void LogBackedUp(ILogger logger, string fileName);
}

/// <summary>Runs the job runner for the lifetime of the host.</summary>
internal sealed class JobRunnerService(JobRunner runner) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => runner.RunAsync(stoppingToken);
}


/// <summary>Fences expired grants; never admits or replays a job.</summary>
internal sealed partial class CoordinationExpiryWorker(CoordinationSourceLifecycleService service, TimeProvider clock,
    ILogger<CoordinationExpiryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await service.ExpireDueAsync(stoppingToken);
                }
                catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    LogExpiryFailed(logger, error);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown. Startup recovery fences all unfinished authority.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Coordination expiry sweep failed; transaction-local expiry remains enforced")]
    private static partial void LogExpiryFailed(ILogger logger, Exception error);
}
