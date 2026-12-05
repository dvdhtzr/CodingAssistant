using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>Explicit owner-local fixture: scripted planning, actual nonstreaming SE transport, real
/// Kestrel/SQLite/browser. Never builds or executes generated source.</summary>
public sealed class ObservatoryActualEngineerTests
{
    [Fact]
    public async Task Actual_local_engineer_metadata_matches_persisted_browser_readback()
    {
        if (Environment.GetEnvironmentVariable("CA_AO2_LIVE") != "1")
        {
            Assert.Skip("Explicit owner-local actual SE qualification only.");
        }

        Assert.True(OperatingSystem.IsWindows());
        var model = Required("CA_AO2_MODEL");
        var web = Required("CA_AO2_WEB");
        var node = Required("CA_AO2_NODE");
        var report = Required("CA_AO2_REPORT");
        var hostRoot = Path.GetFullPath(Path.Combine(web, "..", "CodingAssistant.Host"));
        Assert.True(File.Exists(Path.Combine(hostRoot, "wwwroot", "observatory", "index.html")));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        var token = timeout.Token;
        await using var host = new LiveHost(hostRoot, model);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", host.Owner);
        var status = await client.GetFromJsonAsync<JsonElement>("/api/status", token);
        Assert.False(status.GetProperty("executionEnabled").GetBoolean());
        var catalog = host.Services.GetRequiredService<IModelCatalog>();
        Assert.Contains(model, await catalog.ListAsync(token));
        var digest = await catalog.DigestAsync(model, token);
        Assert.True(Sha256Hex.IsValid(digest), "Installed model digest must be observable before qualification.");

        var project = await Json(await client.PostAsJsonAsync("/api/projects", new
        {
            requestId = HexId.New(),
            title = "AO2 TEST FIXTURE — actual local engineer",
            objective = "Create a simple offline notes page using HTML only.",
        }, token));
        var id = project.GetProperty("id").GetString()!;
        var url = $"/api/projects/{id}";
        await Json(await client.PostAsJsonAsync(url + "/interview/turns", new { expectedSequence = 0, model }, token));
        await Json(await client.PostAsJsonAsync(url + "/interview/turns",
            new { expectedSequence = 1, message = "A simple offline notes page for one person." }, token));
        var spec = (await Json(await client.PostAsJsonAsync(url + "/interview/specifications", new { expectedSequence = 3 }, token)))
            .GetProperty("specification");
        var version = spec.GetProperty("version").GetInt32();
        var sha = spec.GetProperty("sha256").GetString()!;
        await Json(await client.PostAsJsonAsync(url + "/interview/approval", new { version, sha256 = sha }, token));
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var plan = await PlanAsync(client, url, version, sha);
        await Json(await client.PutAsJsonAsync(url + "/agent-models/SoftwareEngineer", new { model }, token));
        var started = await client.PostAsJsonAsync(url + "/engineering-runs", new
        {
            planRevision = 1,
            planSha256 = plan.GetProperty("planSha256").GetString(),
        }, token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("run").GetProperty("id").GetString()!;
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token);
        var run = await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, token);
        var job = run.JobId ?? throw new InvalidOperationException("Engineering job not attached.");
        await host.Services.GetRequiredService<IJobQueue>().WaitAsync(job, token);
        var history = await client.GetFromJsonAsync<JsonElement>(url + "/observatory/invocations", token);
        var entry = Assert.Single(history.GetProperty("invocations").EnumerateArray());
        var invocation = entry.GetProperty("invocationId").GetString()!;
        var watermark = history.GetProperty("watermark").GetInt64();
        var detail = await client.GetFromJsonAsync<JsonElement>(
            $"{url}/observatory/invocations/{invocation}?watermark={watermark}", token);
        var rows = detail.GetProperty("events").EnumerateArray().ToArray();
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("nextAfter").ValueKind);
        var providers = rows.Where(r => r.GetProperty("payload").GetProperty("stage").GetString() == "ProviderObserved").ToArray();
        Assert.NotEmpty(providers);
        var leases = (await client.GetFromJsonAsync<JsonElement>(url + "/inference-leases?limit=200", token))
            .GetProperty("leases").EnumerateArray().ToArray();
        var linked = rows.Where(r => r.GetProperty("payload").GetProperty("stage").GetString() == "LeaseLinked")
            .Select(r => r.GetProperty("payload").GetProperty("leaseId").GetString()).ToArray();
        Assert.All(providers, row =>
        {
            var payload = row.GetProperty("payload");
            var binding = payload.GetProperty("workBinding");
            Assert.Equal(runId, binding.GetProperty("runId").GetString());
            Assert.Equal(job.Value, binding.GetProperty("jobId").GetString());
            Assert.Equal("notes-page", binding.GetProperty("workItemId").GetString());
            var leaseId = payload.GetProperty("leaseId").GetString();
            Assert.Contains(leaseId, linked);
            var lease = Assert.Single(leases, l => l.GetProperty("id").GetString() == leaseId);
            Assert.Equal(model, lease.GetProperty("model").GetString());
            Assert.Equal("SoftwareEngineer", lease.GetProperty("role").GetString());
        });
        var observed = providers.LastOrDefault(row =>
        {
            var provider = row.GetProperty("payload").GetProperty("provider");
            var completion = provider.GetProperty("completion");
            return provider.GetProperty("outcome").GetString() == "AnswerReturned" &&
                completion.ValueKind == JsonValueKind.Object &&
                completion.GetProperty("doneReason").GetString() == "stop" &&
                completion.GetProperty("promptEvalCount").ValueKind == JsonValueKind.Number &&
                completion.GetProperty("evalCount").ValueKind == JsonValueKind.Number;
        });
        Assert.Equal(JsonValueKind.Object, observed.ValueKind);
        var observedPayload = observed.GetProperty("payload");
        var observedLease = Assert.Single(leases, l => l.GetProperty("id").GetString() == observedPayload.GetProperty("leaseId").GetString());
        Assert.Equal("ResponseAccepted", observedLease.GetProperty("state").GetString());
        Assert.Equal(digest, observedLease.GetProperty("modelDigest").GetString());
        Assert.Equal(digest, await catalog.DigestAsync(model, token));
        var completed = await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{runId}", token);
        var state = completed.GetProperty("run").GetProperty("state").GetString();
        var terminal = rows[^1].GetProperty("payload").GetProperty("stage").GetString();

        // The local model need not satisfy the source contract for provider metadata qualification.
        // Keep the separate actual source outcome truthful.
        var expected = new
        {
            project = id,
            invocation,
            runId,
            jobId = job.Value,
            model,
            digest,
            state,
            terminal,
            sequence = observed.GetProperty("sequence").GetInt64(),
            leaseId = observedPayload.GetProperty("leaseId").GetString(),
            round = observedPayload.GetProperty("round").GetInt32(),
            provider = observedPayload.GetProperty("provider"),
        };
        var evidence = report + ".input.json";
        await File.WriteAllTextAsync(evidence, JsonSerializer.Serialize(expected), token);
        var start = new ProcessStartInfo(node)
        {
            WorkingDirectory = web,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(Path.Combine(web, "tests", "owner-se-acceptance.mjs"));
        start.ArgumentList.Add(client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        start.ArgumentList.Add(evidence);
        start.ArgumentList.Add(report);
        using var browser = Process.Start(start) ?? throw new InvalidOperationException("Browser harness failed to start.");
        var stdout = browser.StandardOutput.ReadToEndAsync(token);
        var stderr = browser.StandardError.ReadToEndAsync(token);
        try
        {
            await browser.WaitForExitAsync(token);
            _ = await stdout;
            _ = await stderr;
            Assert.True(browser.ExitCode == 0, "Actual browser correlation failed; no pass report established.");
            Assert.True(File.Exists(report));
        }
        finally
        {
            if (!browser.HasExited)
            {
                browser.Kill(entireProcessTree: true);
                await browser.WaitForExitAsync(CancellationToken.None);
            }

            File.Delete(evidence);
        }
    }

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException("Missing owner qualification setting: " + name);

    private sealed class LiveHost : WebApplicationFactory<Program>
    {
        private readonly string _root;
        private readonly string _model;
        private readonly string _data = Path.Combine(Path.GetTempPath(), "ca-v2-ao2-" + Guid.NewGuid().ToString("N"));

        public string Owner { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

        public LiveHost(string root, string model)
        {
            _root = root;
            _model = model;
            UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseContentRoot(_root);
            builder.UseSetting("CodingAssistant:OwnerToken", Owner);
            builder.UseSetting("CodingAssistant:DataDirectory", _data);
            builder.UseSetting("CodingAssistant:ObservatoryEnabled", "true");
            builder.UseSetting("CodingAssistant:Models:Interview", _model);
            builder.UseSetting("CodingAssistant:Models:Coder", _model);
            builder.ConfigureServices(services => services.AddSingleton<IChatClientFactory, QualificationChat>());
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

    private sealed class QualificationChat(ILoggerFactory logs) : IChatClientFactory
    {
        private readonly ScriptedChat _setup = new();

        public IChatClient Create(string model, AgentPurpose purpose) =>
            purpose == AgentPurpose.SoftwareEngineer
                ? new OllamaChatClient(model, purpose, logs.CreateLogger<OllamaChatClient>())
                : _setup.Create(model, purpose);
    }
}
