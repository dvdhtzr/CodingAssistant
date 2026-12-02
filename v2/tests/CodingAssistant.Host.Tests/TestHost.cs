using System.Collections.Concurrent;
using System.Net.Http.Headers;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

/// <summary>
/// Hosts the real v2 app in memory: real startup (private storage, migrations, job recovery)
/// on a temporary data directory, plus a test job handler and a log capture.
/// </summary>
public sealed class TestHost : WebApplicationFactory<Program>
{
    public const string OwnerToken = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly string _dataDirectory =
        Path.Combine(Path.GetTempPath(), "ca-v2-test-" + Guid.NewGuid().ToString("N"));

    public CapturedLogs Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("CodingAssistant:OwnerToken", OwnerToken);
        builder.UseSetting("CodingAssistant:DataDirectory", _dataDirectory);
        builder.ConfigureLogging(logging => logging.AddProvider(Logs).SetMinimumLevel(LogLevel.Trace));
        builder.ConfigureTestServices(services => services.AddSingleton<IJobHandler, EchoJobHandler>());
    }

    public HttpClient CreateAuthenticatedClient(string token = OwnerToken)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Inserts a project directly; the project API arrives in slice V1.</summary>
    public async Task<Project> SeedProjectAsync()
    {
        var project = Project.Create("Test project", "Test objective", DateTimeOffset.UtcNow);
        var contexts = Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await contexts.CreateDbContextAsync();
        context.Projects.Add(project);
        await context.SaveChangesAsync();
        return project;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_dataDirectory))
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }
}

/// <summary>Succeeds, or throws when the payload asks it to, so tests can drive both paths.</summary>
internal sealed class EchoJobHandler : IJobHandler
{
    public const string Kind = "test.echo";

    string IJobHandler.Kind => Kind;

    public Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation) =>
        job.Payload<EchoPayload>().Throw
            ? throw new InvalidOperationException("Echo handler failure requested by the test")
            : Task.FromResult(JobOutcome.Success);
}

internal sealed record EchoPayload(bool Throw);

/// <summary>Captures every log message and exception text written by the host.</summary>
public sealed class CapturedLogs : ILoggerProvider
{
    public ConcurrentQueue<string> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(CapturedLogs owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            owner.Entries.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {exception}");
    }
}
