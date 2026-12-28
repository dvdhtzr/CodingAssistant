using CodingAssistant.Application.Observatory;
using CodingAssistant.Host.Activity;
using CodingAssistant.Host.Capabilities;
using CodingAssistant.Host.Composition;
using CodingAssistant.Host.Configuration;
using CodingAssistant.Host.Endpoints;
using CodingAssistant.Host.Errors;
using CodingAssistant.Host.Security;
using CodingAssistant.Infrastructure;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.AspNetCore.Http.Connections;

// Explicit inert fixture mode: no project host, storage, inference or execution services.
if (args is ["--serve-ak2-fixture", var fixturePort])
{
    if (!int.TryParse(fixturePort, System.Globalization.CultureInfo.InvariantCulture, out var port) || port == 0)
    {
        throw new InvalidOperationException("Specify an explicit local MCP fixture port.");
    }

    await using var fixture = McpFixtureServer.Create(port, "WAL");
    Console.WriteLine("Read-only AK2 fixture on IPv4 loopback; no project or model access.");
    await fixture.RunAsync();
    return;
}

var initializeObservatoryKey = args is ["--initialize-observatory-key"];
var builder = WebApplication.CreateBuilder(initializeObservatoryKey ? [] : args);

if (initializeObservatoryKey)
{
    // Explicit offline maintenance command, no listener, owner token creation or migration.
    var settings = builder.Configuration.GetSection(CodingAssistantOptions.Section).Get<CodingAssistantOptions>()
        ?? new CodingAssistantOptions();
    if (!settings.ObservatoryEnabled || !settings.ObservatoryProtectedCaptureEnabled || !OperatingSystem.IsWindows())
    {
        throw new InvalidOperationException("Protected Observatory key initialization requires both workspace and protected capture availability on Windows.");
    }

    try
    {
        await InfrastructureServices.InitializeObservatoryKeyAsync(settings.DataDirectory, CancellationToken.None);
        Console.WriteLine("Protected Observatory key initialized. No project consent changed.");
        return;
    }
    catch (Exception)
    {
        // Do not print paths, key exceptions or SQL details.
        throw new InvalidOperationException("Protected Observatory key initialization unavailable; no automatic replacement is permitted.");
    }
}

var options = (builder.Configuration.GetSection(CodingAssistantOptions.Section).Get<CodingAssistantOptions>()
    ?? new CodingAssistantOptions()).ResolveOwnerToken();
var problems = options.Validate();
if (problems.Count > 0)
{
    // Fail before opening any listener.
    throw new InvalidOperationException(string.Join(Environment.NewLine, problems));
}

builder.WebHost.UseUrls(options.BindUrl);
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Limits.MaxRequestBodySize = 16 * 1024;
    kestrel.AddServerHeader = false;
});

// See docs/LOGGING.md. Request logs can contain raw URLs and query strings.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);

builder.Services.AddCodingAssistant(options);

var app = builder.Build();
try
{
    await app.InitializeCodingAssistantAsync(CancellationToken.None);
}
catch (DataDirectoryInUseException error)
{
    await Console.Error.WriteLineAsync(error.Message + " This copy will close and running work is not affected. " +
        "If the other copy uses the default settings, open " + options.BindUrl + ".");
    Environment.ExitCode = 1;
    return;
}

app.UseCodingAssistantSecurity();
app.UseHttpActivityLedger();
app.MapProductWorkspace(options);
app.MapObservatoryWorkspace(options);

var api = app.MapGroup("/api").WithErrorMapping();
app.MapSystemEndpoints(api);
api.MapProjectEndpoints();
if (options.KnowledgeEnabled)
{
    api.MapKnowledgeEndpoints();
}

if (options.McpFixtureEnabled)
{
    api.MapMcpFixtureEndpoints();
}

api.MapInferenceEndpoints();
api.MapActivityEndpoints();
api.MapDiscoveryEndpoints();
api.MapPlanningEndpoints();
api.MapCoordinationEndpoints();
api.MapDelegationEndpoints();
api.MapCollaborationEndpoints();
api.MapWorkPlanEndpoints();
api.MapEngineeringEndpoints();
if (options.ObservatoryEnabled)
{
    api.MapObservatorySourceWrites();
    if (options.ObservatoryRoleCoverageEnabled)
    {
        api.MapObservatoryLineage();
        api.MapObservatoryArtifacts();
    }

    api.MapObservatoryHistory(options.ObservatoryRoleCoverageEnabled);
    api.MapObservatoryLive();
    api.MapObservatoryRecording();
    // Production registration requires both explicit availability flags on Windows;
    // individual protected operations still enforce current project consent.
    if (app.Services.GetService<IProtectedCaptureReader>() is not null)
    {
        api.MapObservatoryProtectedCaptures();
        if (app.Services.GetService<IObservatoryDiagnosticAccess>() is not null)
        {
            api.MapObservatoryDiagnosticAccess();
        }
        if (app.Services.GetService<IRecordingPolicyControl>() is not null)
        {
            api.MapObservatoryPolicyControl();
            if (app.Services.GetService<IObservatoryRetention>() is not null)
            {
                api.MapObservatoryRetention();
            }
        }
    }
}

api.MapLeadReviewEndpoints();
api.MapQaReviewEndpoints();
api.MapWebTestEndpoints();
api.MapRepositoryRunEndpoints();
api.MapProjectChangeEndpoints();
api.MapProjectReviewEndpoints();
api.MapRepairProposalEndpoints();
api.MapRepairRecoveryEndpoints();
api.MapRepairCycleEndpoints();
api.MapAtlasImportEndpoints();
api.MapProjectGuideEndpoints();
api.MapDraftEndpoints();
api.MapTaskBuildEndpoints();
api.MapM1ExecutionEndpoints();
app.MapHub<ActivityHub>(ActivityHub.Path, hub => hub.Transports = HttpTransportType.LongPolling);
app.MapOpenApi("/api/openapi/{documentName}.json");

await app.RunAsync();

/// <summary>Entry point; public so integration tests can host the app.</summary>
public partial class Program;
