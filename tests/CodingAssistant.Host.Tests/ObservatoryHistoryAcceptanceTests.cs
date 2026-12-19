using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ActivityEvent = CodingAssistant.Domain.Activity.ActivityEvent;

namespace CodingAssistant.Host.Tests;

/// <summary>Explicit owner-local real Kestrel/SQLite history and browser qualification. No inference.</summary>
public sealed class ObservatoryHistoryAcceptanceTests
{
    private const int Backlog = 11000;

    [Fact]
    public async Task Large_history_survives_restart_and_project_delete_removes_only_owned_rows()
    {
        if (Environment.GetEnvironmentVariable("CA_AO2_HISTORY_QUALIFY") != "1")
        {
            Assert.Skip("Explicit owner-local history qualification only.");
        }

        Assert.True(OperatingSystem.IsWindows());
        var web = Required("CA_AO2_WEB");
        var node = Required("CA_AO2_NODE");
        var report = Required("CA_AO2_REPORT");
        var root = Path.GetFullPath(Path.Combine(web, "..", "CodingAssistant.Host"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        var data = Path.Combine(Path.GetTempPath(), "ca-v2-ao2-history-" + Guid.NewGuid().ToString("N"));
        var old = HexId.New();
        ProjectId project;
        ProjectId other;
        long first;
        long last;
        long otherSequence;
        try
        {
            await using (var host = new HistoryHost(root, data))
            {
                using var startup = host.CreateClient();
                var projects = host.Services.GetRequiredService<ProjectService>();
                project = (await projects.CreateAsync(new CreateProjectRequest(HexId.New(),
                    "AO2 TEST FIXTURE — large history", "Model-free history fixture."), token)).Id;
                other = (await projects.CreateAsync(new CreateProjectRequest(HexId.New(),
                    "AO2 TEST FIXTURE — isolated project", "Separate history fixture."), token)).Id;
                await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token);
                var oldest = Fixture(project, old, "InvocationStarted", 0);
                var stopped = Fixture(project, old, "InvocationStopped", 1);
                var isolated = Fixture(other, old, "InvocationStarted", 0);
                db.ActivityEvents.AddRange(oldest, stopped, isolated);
                await db.SaveChangesAsync(token);
                first = oldest.Sequence;
                otherSequence = isolated.Sequence;
                var batch = Enumerable.Range(0, Backlog).Select(i => Fixture(project, HexId.New(), "RoundStarted", 1)).ToArray();
                db.ActivityEvents.AddRange(batch);
                await db.SaveChangesAsync(token);
                last = batch[^1].Sequence;
            }

            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            await using var reopened = new HistoryHost(root, data);
            using var client = reopened.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reopened.Owner);
            var url = $"/api/projects/{project.Value}";
            var path = url + "/observatory/invocations";
            var warm = await client.GetFromJsonAsync<JsonElement>(path, token);
            Assert.Equal(last, warm.GetProperty("watermark").GetInt64());
            Assert.Equal(25, warm.GetProperty("invocations").GetArrayLength());
            Assert.Equal(last, warm.GetProperty("invocations")[0].GetProperty("lastSequence").GetInt64());

            var samples = new List<double>();
            for (var i = 0; i < 20; i++)
            {
                var started = Stopwatch.GetTimestamp();
                var result = await client.GetFromJsonAsync<JsonElement>($"{path}?prefix={old}", token);
                var entry = Assert.Single(result.GetProperty("invocations").EnumerateArray());
                Assert.Equal(old, entry.GetProperty("invocationId").GetString());
                Assert.Equal(first, entry.GetProperty("firstSequence").GetInt64());
                Assert.Equal(2, entry.GetProperty("observationCount").GetInt32());
                var detail = await client.GetFromJsonAsync<JsonElement>($"{path}/{old}?watermark={last}", token);
                Assert.Equal(2, detail.GetProperty("events").GetArrayLength());
                Assert.Equal(first, detail.GetProperty("events")[0].GetProperty("sequence").GetInt64());
                samples.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }

            using var anonymous = reopened.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path, token)).StatusCode);
            var isolatedDetail = await client.GetFromJsonAsync<JsonElement>(
                $"/api/projects/{other.Value}/observatory/invocations/{old}?watermark={last}", token);
            var isolatedRow = Assert.Single(isolatedDetail.GetProperty("events").EnumerateArray());
            Assert.Equal(otherSequence, isolatedRow.GetProperty("sequence").GetInt64());

            var start = new ProcessStartInfo(node)
            {
                WorkingDirectory = web,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add(Path.Combine(web, "tests", "owner-history-acceptance.mjs"));
            start.ArgumentList.Add(client.BaseAddress!.GetLeftPart(UriPartial.Authority));
            start.ArgumentList.Add(project.Value);
            start.ArgumentList.Add(old);
            start.ArgumentList.Add(first.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add(last.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add(report + ".browser.json");
            using var browser = Process.Start(start) ?? throw new InvalidOperationException("Browser harness did not start.");
            var stdout = browser.StandardOutput.ReadToEndAsync(token);
            var stderr = browser.StandardError.ReadToEndAsync(token);
            try
            {
                await browser.WaitForExitAsync(token);
                _ = await stdout;
                var diagnostic = await stderr;
                Assert.True(browser.ExitCode == 0, diagnostic);
            }
            finally
            {
                if (!browser.HasExited)
                {
                    browser.Kill(entireProcessTree: true);
                    await browser.WaitForExitAsync(CancellationToken.None);
                }
            }

            using var browserEvidence = JsonDocument.Parse(await File.ReadAllTextAsync(report + ".browser.json", token));
            Assert.True(browserEvidence.RootElement.GetProperty("passed").GetBoolean());
            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(url, token)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path, token)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{path}/{old}?watermark={last}", token)).StatusCode);
            await using var readback = await reopened.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token);
            Assert.False(await readback.ActivityEvents.AnyAsync(e => e.ProjectId == project, token));
            Assert.True(await readback.ActivityEvents.AnyAsync(e => e.ProjectId == other && e.Sequence == otherSequence, token));
            var resultReport = new
            {
                passed = true,
                classification = "MODEL_FREE_RESTART_HISTORY_BROWSER_FIXTURE",
                fixtureObservations = Backlog + 2,
                restart = true,
                projectDeletionCascade = true,
                otherProjectPreserved = true,
                historyApiSamplesMs = samples,
                historyApiP95Ms = samples.Order().ElementAt(18),
                browser = browserEvidence.RootElement,
            };
            await File.WriteAllTextAsync(report, JsonSerializer.Serialize(resultReport, new JsonSerializerOptions { WriteIndented = true }), token);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(data))
            {
                Directory.Delete(data, recursive: true);
            }
        }
    }

    private static ActivityEvent Fixture(ProjectId project, string invocation, string stage, int round) =>
        ActivityEvent.Create(project, "ObservatoryInvocationObserved", DateTimeOffset.UtcNow,
            new ActivityDetails(ActivityActor.SoftwareEngineer, ReferenceType: "ObservatoryInvocation",
                ReferenceId: invocation, PayloadJson: JsonSerializer.Serialize(new
                {
                    schemaVersion = 1,
                    stage,
                    round,
                    attempt = round,
                    leaseId = (string?)null,
                    hostMessageCount = (int?)null,
                })));

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException("Missing qualification setting: " + name);

    private sealed class HistoryHost : WebApplicationFactory<Program>
    {
        private readonly string _root;
        private readonly string _data;

        public string Owner { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

        public HistoryHost(string root, string data)
        {
            _root = root;
            _data = data;
            UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseContentRoot(_root);
            builder.UseSetting("CodingAssistant:OwnerToken", Owner);
            builder.UseSetting("CodingAssistant:DataDirectory", _data);
            builder.UseSetting("CodingAssistant:ObservatoryEnabled", "true");
        }
    }
}
