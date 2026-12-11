using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ActivityEvent = CodingAssistant.Domain.Activity.ActivityEvent;

namespace CodingAssistant.Host.Tests;

/// <summary>Owner-only real Kestrel/SQLite/SignalR/browser qualification. Synthetic data exists
/// only in disposable test databases. No production route, model, container or execution.</summary>
public sealed class ObservatoryOwnerAcceptanceTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Measure_operational_browser_budgets()
    {
        if (Environment.GetEnvironmentVariable("CA_AO1_QUALIFY") != "1")
        {
            Assert.Skip("Explicit owner-local Observatory qualification only.");
        }

        Assert.True(OperatingSystem.IsWindows());
        var web = Required("CA_AO1_WEB");
        var node = Required("CA_AO1_NODE");
        var report = Required("CA_AO1_REPORT");
        Assert.True(File.Exists(node));
        var hostRoot = Path.GetFullPath(Path.Combine(web, "..", "CodingAssistant.Host"));
        Assert.True(File.Exists(Path.Combine(hostRoot, "wwwroot", "observatory", "index.html")));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var token = timeout.Token;

        await using var off = new QualificationHost(hostRoot, false);
        await using var on = new QualificationHost(hostRoot, true);
        using var offClient = off.CreateClient();
        using var onClient = on.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await offClient.GetAsync("/observatory", token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await onClient.GetAsync("/observatory", token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await onClient.GetAsync("/api/projects", token)).StatusCode);

        var active = await NewProject(on, "AO1 TEST FIXTURE — live", token);
        var disabled = await NewProject(off, "AO1 TEST FIXTURE — disabled", token);
        var start = new ProcessStartInfo(node)
        {
            WorkingDirectory = web,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(Path.Combine(web, "tests", "owner-acceptance.mjs"));
        start.ArgumentList.Add(onClient.BaseAddress!.GetLeftPart(UriPartial.Authority));
        start.ArgumentList.Add(active.Value);
        start.ArgumentList.Add(report);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Node failed to start.");
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
            {
                using var request = JsonDocument.Parse(line);
                var reply = await Dispatch(request.RootElement, on, off, active, disabled, token);
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(reply, Json).AsMemory(), token);
                await process.StandardInput.FlushAsync(token);
            }

            await process.WaitForExitAsync(token);
            var diagnostics = await stderr;
            Assert.True(process.ExitCode == 0, diagnostics);
            Assert.True(File.Exists(report), "Browser measurement report is missing.");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    private static async Task<object> Dispatch(JsonElement request, QualificationHost on, QualificationHost off,
        ProjectId active, ProjectId disabled, CancellationToken token)
    {
        var action = request.GetProperty("action").GetString();
        switch (action)
        {
            case "append":
                var row = Fixture(active, "live");
                await off.Services.GetRequiredService<IActivityWriter>().AppendAsync(Fixture(disabled, "live"), token);
                await on.Services.GetRequiredService<IActivityWriter>().AppendAsync(row, token);
                var committedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                await on.Services.GetRequiredService<IActivityNotifier>().NotifyAsync(active, token);
                return new { row.Sequence, committedMs };
            case "backlog":
                _ = await Seed(off, disabled, 1000, token);
                return new { sequences = await Seed(on, active, 1000, token) };
            case "large":
                var offProject = await NewProject(off, "AO1 TEST FIXTURE — 10,000", token);
                _ = await Seed(off, offProject, 10_000, token);
                var project = await NewProject(on, "AO1 TEST FIXTURE — 10,000", token);
                return new { projectId = project.Value, sequences = await Seed(on, project, 10_000, token) };
            case "workload":
                var enabled = request.GetProperty("enabled").GetBoolean();
                var workloadHost = enabled ? on : off;
                var workloadProject = enabled ? active : disabled;
                var ms = await Workload(workloadHost, workloadProject, token);
                await using (var db = await workloadHost.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token))
                {
                    var lastSequence = await db.ActivityEvents.Where(row => row.ProjectId == workloadProject).MaxAsync(row => row.Sequence, token);
                    return new { ms, lastSequence };
                }
            default:
                throw new InvalidOperationException("Unrecognized fixture action.");
        }
    }

    private static async Task<ProjectId> NewProject(QualificationHost host, string title, CancellationToken token)
    {
        var project = await host.Services.GetRequiredService<ProjectService>().CreateAsync(
            new CreateProjectRequest(HexId.New(), title, "Model-free owner acceptance fixture only."), token);
        return project.Id;
    }

    private static ActivityEvent Fixture(ProjectId project, string scenario) =>
        ActivityEvent.Create(project, "JobSucceeded", DateTimeOffset.UtcNow,
            new ActivityDetails(ReferenceType: "AO1TestFixture", ReferenceId: scenario));

    private static async Task<long[]> Seed(QualificationHost host, ProjectId project, int count, CancellationToken token)
    {
        // Bulk preload is exclusively test fixture setup; it is not a product event writer.
        var rows = Enumerable.Range(0, count).Select(_ => Fixture(project, "backlog")).ToArray();
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token);
        foreach (var row in rows)
        {
            db.ActivityEvents.Add(row);
        }

        await db.SaveChangesAsync(token);
        await host.Services.GetRequiredService<IActivityNotifier>().NotifyAsync(project, token);
        return [.. rows.Select(row => row.Sequence).Order()];
    }

    private static async Task<double> Workload(QualificationHost host, ProjectId project, CancellationToken token)
    {
        var jobs = host.Services.GetRequiredService<IJobQueue>();
        var started = Stopwatch.GetTimestamp();
        for (var i = 0; i < 20; i++)
        {
            var id = await jobs.EnqueueAsync(EchoJobHandler.Kind, project, new EchoPayload(false), null, token);
            var job = await jobs.WaitAsync(id, token);
            Assert.Equal(JobState.Succeeded, job.State);
        }

        return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private static string Required(string key) =>
        Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing owner qualification input: " + key);

    private sealed class QualificationHost : WebApplicationFactory<Program>
    {
        private readonly string _root;
        private readonly bool _enabled;
        private readonly string _data = Path.Combine(Path.GetTempPath(), "ca-v2-ao1-" + Guid.NewGuid().ToString("N"));
        private readonly string _owner = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

        public QualificationHost(string root, bool enabled)
        {
            _root = root;
            _enabled = enabled;
            UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseContentRoot(_root);
            builder.UseSetting("CodingAssistant:OwnerToken", _owner);
            builder.UseSetting("CodingAssistant:DataDirectory", _data);
            builder.UseSetting("CodingAssistant:ObservatoryEnabled", _enabled ? "true" : "false");
            builder.UseSetting("CodingAssistant:ObservatoryRoleCoverageEnabled",
                _enabled && Environment.GetEnvironmentVariable("CA_AO4_BROWSER_QUALIFY") == "1" ? "true" : "false");
            builder.ConfigureServices(services => services.AddSingleton<IJobHandler, EchoJobHandler>());
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_data))
            {
                Directory.Delete(_data, recursive: true);
            }
        }
    }
}
