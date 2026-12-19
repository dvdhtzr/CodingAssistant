using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

/// <summary>Owner-local compiled product against real loopback Kestrel and isolated SQLite.
/// Scripted role replies only; never executes generated application source.</summary>
public sealed class Ef4CoordinationBrowserAcceptanceTests
{
    [Fact]
    public async Task Browser_approves_bounded_grants_and_host_dispatches_exact_successors()
    {
        if (Environment.GetEnvironmentVariable("CA_EF4_QUALIFY") != "1")
        {
            Assert.Skip("Explicit owner-local EF4 browser qualification only.");
        }

        Assert.True(OperatingSystem.IsWindows());
        var web = Required("CA_EF4_WEB");
        var node = Required("CA_EF4_NODE");
        var report = Required("CA_EF4_REPORT");
        var hostRoot = Path.GetFullPath(Path.Combine(web, "..", "CodingAssistant.Host"));
        Assert.True(File.Exists(Path.Combine(hostRoot, "wwwroot", "product", "product.html")));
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
        using var client = host.CreateAuthenticatedClient();
        using var anonymous = host.CreateClient();
        using var denied = await anonymous.GetAsync("/api/projects", token);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        var start = new ProcessStartInfo(node)
        {
            WorkingDirectory = web,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(Path.Combine(web, "tests", "owner-ef4-acceptance.mjs"));
        start.ArgumentList.Add(client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        start.ArgumentList.Add(report);
        // Known fixture token only, never an owner production credential or evidence field.
        start.Environment["CA_EF4_FIXTURE_TOKEN"] = TestHost.OwnerToken;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Node failed to start.");
        var stderr = process.StandardError.ReadToEndAsync(token);
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        try
        {
            await process.WaitForExitAsync(token);
            var diagnostics = await stderr + await stdout;
            Assert.True(process.ExitCode == 0, diagnostics);
            Assert.True(File.Exists(report), "EF4 browser evidence missing.");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }

        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(report, token));
        var result = document.RootElement;
        Assert.True(result.GetProperty("passed").GetBoolean());
        var project = result.GetProperty("projectId").GetString()!;
        var retained = result.GetProperty("manualProjectId").GetString()!;
        Assert.NotEqual(project, retained);
        var url = "/api/projects/" + project;
        var status = await client.GetFromJsonAsync<JsonElement>(url + "/coordination", token);
        foreach (var phase in new[] { "planning", "source" })
        {
            var grant = status.GetProperty(phase);
            Assert.Equal("Completed", grant.GetProperty("state").GetString());
            Assert.Equal(project, grant.GetProperty("projectId").GetString());
            Assert.False(grant.GetProperty("executionEnabled").GetBoolean());
            Assert.False(grant.GetProperty("sourceWriteAuthorized").GetBoolean());
            Assert.False(grant.GetProperty("mayReplay").GetBoolean());
            var expected = phase == "planning"
                ? new[] { "DraftSpecification", "RecommendTechnologyStack", "RecommendArchitectureStyle", "DraftPlan" }
                : new[] { "AdmitInitialSource", "LeadReview", "QaReview" };
            var operations = grant.GetProperty("operations").EnumerateArray().ToArray();
            Assert.Equal(expected, operations.Select(o => o.GetProperty("operation").GetString()));
            Assert.Equal(expected.Length, operations.Select(o => o.GetProperty("jobId").GetString()).Distinct().Count());
            Assert.All(operations, operation =>
            {
                Assert.Equal("Succeeded", operation.GetProperty("state").GetString());
                Assert.Equal("Succeeded", operation.GetProperty("jobState").GetString());
                Assert.Equal(1, operation.GetProperty("attempt").GetInt32());
                Assert.True(operation.GetProperty("durableSuccessPair").GetBoolean());
                Assert.True(operation.GetProperty("receiptPresent").GetBoolean());
            });
            Assert.True(JsonElement.DeepEquals(result.GetProperty(phase), grant), "Browser and persisted grant differ.");
            var exact = await client.GetFromJsonAsync<JsonElement>(url + "/coordination/grants/" +
                grant.GetProperty("grantId").GetString() + "?phase=" + grant.GetProperty("phase").GetString(), token);
            Assert.Equal(grant.GetRawText(), exact.GetRawText());
        }

        var manual = await client.GetFromJsonAsync<JsonElement>("/api/projects/" + retained + "/coordination", token);
        Assert.Equal(JsonValueKind.Null, manual.GetProperty("planning").ValueKind);
        Assert.Equal(JsonValueKind.Null, manual.GetProperty("source").ValueKind);
        var manualInterview = await client.GetFromJsonAsync<JsonElement>("/api/projects/" + retained + "/interview", token);
        Assert.Equal("Draft", manualInterview.GetProperty("specification").GetProperty("status").GetString());
        var interview = await client.GetFromJsonAsync<JsonElement>(url + "/interview", token);
        var specification = interview.GetProperty("specification");
        Assert.Equal("Approved", specification.GetProperty("status").GetString());
        var plan = (await client.GetFromJsonAsync<JsonElement>(url + "/implementation-plan", token)).GetProperty("plan");
        Assert.Equal("Approved", plan.GetProperty("status").GetString());
        var run = (await client.GetFromJsonAsync<JsonElement>(url + "/engineering-runs/latest", token)).GetProperty("snapshot");
        Assert.Equal("Generated", run.GetProperty("run").GetProperty("state").GetString());
        Assert.Equal(result.GetProperty("runId").GetString(), run.GetProperty("run").GetProperty("id").GetString());
        var file = Assert.Single(run.GetProperty("files").EnumerateArray());
        Assert.Equal(result.GetProperty("fileSha256").GetString(), file.GetProperty("sha256").GetString());
        foreach (var kind in new[] { "lead", "qa" })
        {
            var review = (await client.GetFromJsonAsync<JsonElement>(url + "/" + kind + "-reviews/latest", token)).GetProperty("snapshot");
            Assert.Equal("Reviewed", review.GetProperty("state").GetString());
            Assert.Equal(result.GetProperty("runId").GetString(), review.GetProperty("runId").GetString());
        }

        Assert.Equal(1, host.Chat.EngineerCalls);
        var delivery = await client.GetFromJsonAsync<JsonElement>(url + "/delivery-evidence", token);
        foreach (var key in new[] { "executionEnabled", "verified", "productAccepted", "deliveryAllowed" })
        {
            Assert.False(delivery.GetProperty(key).GetBoolean());
        }

        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token);
        Assert.Empty(await db.NativePilotAttempts.ToArrayAsync(token));
        Assert.Empty(await db.M1RunIntents.ToArrayAsync(token));
        Assert.Empty(await db.SourceSmokeReceipts.ToArrayAsync(token));
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(report)!, "ef4-persisted.json"),
            JsonSerializer.Serialize(new
            {
                projectId = project,
                manualProjectId = retained,
                planning = status.GetProperty("planning"),
                source = status.GetProperty("source"),
                specificationSha256 = specification.GetProperty("sha256").GetString(),
                planSha256 = plan.GetProperty("planSha256").GetString(),
                runId = result.GetProperty("runId").GetString(),
                fileSha256 = file.GetProperty("sha256").GetString(),
                engineerCalls = host.Chat.EngineerCalls,
                executionEnabled = false,
                verified = false,
                productAccepted = false,
                deliveryAllowed = false,
            }), token);
    }

    private static string Required(string key) =>
        Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing owner qualification input: " + key);
}
