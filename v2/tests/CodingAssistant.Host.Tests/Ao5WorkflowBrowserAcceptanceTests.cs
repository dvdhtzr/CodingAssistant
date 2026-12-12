using System.Diagnostics;
using System.Net;
using System.Text.Json;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ActivityEvent = CodingAssistant.Domain.Activity.ActivityEvent;

namespace CodingAssistant.Host.Tests;

/// <summary>Real owner-local Kestrel, SQLite, built SPA and existing source-only workflows.
/// All model replies are deterministic fixtures; no generated source is executed.</summary>
public sealed class Ao5WorkflowBrowserAcceptanceTests
{
    [Fact]
    public async Task Real_persisted_handoffs_and_retry_are_selectable_in_all_workflow_views()
    {
        if (Environment.GetEnvironmentVariable("CA_AO5_QUALIFY") != "1")
        {
            Assert.Skip("Explicit owner-local AO5 browser qualification only.");
        }

        Assert.True(OperatingSystem.IsWindows());
        var web = Required("CA_AO5_WEB");
        var node = Required("CA_AO5_NODE");
        var report = Required("CA_AO5_REPORT");
        var hostRoot = Path.GetFullPath(Path.Combine(web, "..", "CodingAssistant.Host"));
        Assert.True(File.Exists(Path.Combine(hostRoot, "wwwroot", "observatory", "index.html")));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        using var host = new TestHost
        {
            ObservatoryEnabled = true,
            RoleObservationEnabled = true,
            QualificationWebRoot = hostRoot,
        };
        host.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await new EngineeringEndpointTests(host).CheckApprovedPlanWorkflowAsync(waitForDurableJob: true);
        await new EngineeringEndpointTests(host).Rejected_output_stops_the_run_safely_with_receipts_and_no_download();
        var large = await host.SeedProjectAsync("AO5 TEST FIXTURE — 10,000 events");
        using var client = host.CreateAuthenticatedClient();
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/projects", token)).StatusCode);
        var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        string evidence;
        await using (var db = await contexts.CreateDbContextAsync(token))
        {
            var rows = await db.ActivityEvents.AsNoTracking().OrderBy(r => r.Sequence).ToArrayAsync(token);
            var observed = rows.Where(r => r.Kind == "ObservatoryInvocationObserved").Select(r =>
                (Row: r, Payload: JsonSerializer.Deserialize<JsonElement>(r.PayloadJson))).ToArray();
            var stopped = Assert.Single(observed, r => r.Row.Actor == ActivityActor.SoftwareEngineer &&
                r.Payload.GetProperty("stage").GetString() == "InvocationStopped" &&
                r.Payload.TryGetProperty("operation", out var operation) && operation.GetProperty("id").GetString() == "SoftwareEngineerImplementation");
            var retry = observed.Where(r => r.Row.ProjectId == stopped.Row.ProjectId && r.Row.ReferenceId == stopped.Row.ReferenceId).ToArray();
            Assert.False(string.IsNullOrWhiteSpace(stopped.Row.ReferenceId));
            Assert.Equal(2, retry.Count(r => r.Payload.GetProperty("stage").GetString() == "CorrectionAppended"));
            Assert.Equal(3, retry.Count(r => r.Payload.GetProperty("stage").GetString() == "ValidationRejected"));
            Assert.Equal([1, 2, 3], retry.Where(r => r.Payload.GetProperty("stage").GetString() == "RoundStarted")
                .Select(r => r.Payload.GetProperty("attempt").GetInt32()));
            Assert.DoesNotContain(retry, r => r.Payload.GetProperty("stage").GetString() == "CandidateAccepted");
            var assignments = rows.Where(r => r.Kind == "TaskAssignment").ToArray();
            Assert.Equal(2, assignments.Select(r => r.ProjectId).Distinct().Count());
            Assert.Contains(assignments, r => r.ProjectId == stopped.Row.ProjectId);
            var project = Assert.Single(assignments.Select(r => r.ProjectId).Distinct(), id => id != stopped.Row.ProjectId);
            var handoffs = rows.Where(r => r.ProjectId == project && ActivityCatalog.HandoffKinds.Contains(r.Kind) &&
                r.ToActor.HasValue && r.Actor != r.ToActor.Value).ToArray();
            Assert.Contains(handoffs, r => r.Kind == "SpecificationHandoff");
            Assert.Contains(handoffs, r => r.Kind == "TaskAssignment");
            Assert.True(handoffs.SelectMany(r => new[] { r.Actor, r.ToActor!.Value }).Distinct().Count() >= 3);
            Assert.All(handoffs, r =>
            {
                Assert.False(string.IsNullOrWhiteSpace(r.ReferenceId));
                Assert.False(string.IsNullOrWhiteSpace(r.ReferenceType));
            });
            Assert.Empty(await db.NativePilotAttempts.ToArrayAsync(token));
            Assert.Empty(await db.M1RunIntents.ToArrayAsync(token));
            Assert.Empty(await db.SourceSmokeReceipts.ToArrayAsync(token));
            var preload = Enumerable.Range(0, 10_000).Select(_ => ActivityEvent.Create(large.Id, "JobSucceeded", DateTimeOffset.UtcNow,
                new ActivityDetails(ReferenceType: "AO5TestFixture", ReferenceId: "bounded-window"))).ToArray();
            db.ActivityEvents.AddRange(preload);
            await db.SaveChangesAsync(token);
            evidence = JsonSerializer.Serialize(new
            {
                project = project.Value,
                handoffs = handoffs.Select(r => new
                {
                    sequence = r.Sequence,
                    kind = r.Kind,
                    from = r.Actor.ToString(),
                    to = r.ToActor!.Value.ToString(),
                    referenceType = r.ReferenceType,
                    referenceId = r.ReferenceId,
                    classification = r.Origin == ActivityOrigin.HostObservation ? "recorded-handoff" : "recorded-proposal"
                }),
                projectRows = rows.Where(r => r.ProjectId == project).Select(r => new
                {
                    sequence = r.Sequence,
                    kind = r.Kind,
                    actor = r.Actor.ToString(),
                    to = r.ToActor?.ToString(),
                    origin = r.Origin.ToString(),
                    referenceType = r.ReferenceType,
                    referenceId = r.ReferenceId
                }),
                retryRows = rows.Where(r => r.ProjectId == stopped.Row.ProjectId).Select(r => new
                {
                    sequence = r.Sequence,
                    kind = r.Kind,
                    actor = r.Actor.ToString(),
                    to = r.ToActor?.ToString(),
                    origin = r.Origin.ToString(),
                    referenceType = r.ReferenceType,
                    referenceId = r.ReferenceId
                }),
                retryProject = stopped.Row.ProjectId.Value,
                retry = retry.Select(r => new
                {
                    sequence = r.Row.Sequence,
                    stage = r.Payload.GetProperty("stage").GetString(),
                    round = r.Payload.GetProperty("round").GetInt32(),
                    attempt = r.Payload.GetProperty("attempt").GetInt32()
                }),
                stoppedSequence = stopped.Row.Sequence,
                largeProject = large.Id.Value,
                largeLastSequence = preload.Max(r => r.Sequence),
            });
        }

        var expected = Path.Combine(Path.GetDirectoryName(report)!, "ao5-expected-evidence.json");
        await File.WriteAllTextAsync(expected, evidence, token);
        var start = new ProcessStartInfo(node)
        {
            WorkingDirectory = web,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(Path.Combine(web, "tests", "owner-workflow-acceptance.mjs"));
        start.ArgumentList.Add(client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        start.ArgumentList.Add(expected);
        start.ArgumentList.Add(report);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Node failed to start.");
        var stderr = process.StandardError.ReadToEndAsync(token);
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        try
        {
            await process.WaitForExitAsync(token);
            var diagnostics = await stderr + await stdout;
            Assert.True(process.ExitCode == 0, diagnostics);
            Assert.True(File.Exists(report), "AO5 browser evidence missing.");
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

    private static string Required(string key) =>
        Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing owner qualification input: " + key);
}
