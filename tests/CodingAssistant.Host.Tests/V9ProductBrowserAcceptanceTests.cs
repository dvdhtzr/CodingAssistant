using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

/// <summary>Owner-local compiled product against real loopback Kestrel and isolated SQLite.
/// Scripted role replies only; never executes generated application source.</summary>
public sealed class V9ProductBrowserAcceptanceTests
{
    [Fact]
    public async Task Product_browser_drives_and_reopens_the_persisted_source_only_workflow()
    {
        if (Environment.GetEnvironmentVariable("CA_V9_QUALIFY") != "1")
        {
            Assert.Skip("Explicit owner-local V9 browser qualification only.");
        }

        Assert.True(OperatingSystem.IsWindows());
        var web = Required("CA_V9_WEB");
        var node = Required("CA_V9_NODE");
        var report = Required("CA_V9_REPORT");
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
        start.ArgumentList.Add(Path.Combine(web, "tests", "owner-product-acceptance.mjs"));
        start.ArgumentList.Add(client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        start.ArgumentList.Add(report);
        // Known fixture token only, never an owner production credential or evidence field.
        start.Environment["CA_V9_FIXTURE_TOKEN"] = TestHost.OwnerToken;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Node failed to start.");
        var stderr = process.StandardError.ReadToEndAsync(token);
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        try
        {
            await process.WaitForExitAsync(token);
            var diagnostics = await stderr + await stdout;
            Assert.True(process.ExitCode == 0, diagnostics);
            Assert.True(File.Exists(report), "V9 browser evidence missing.");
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
        var deletedProject = result.GetProperty("deletedProjectId").GetString()!;
        var url = "/api/projects/" + project;
        using var missing = await client.GetAsync("/api/projects/" + deletedProject, token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var interview = await client.GetFromJsonAsync<JsonElement>(url + "/interview", token);
        var specification = interview.GetProperty("specification");
        Assert.Equal("Approved", specification.GetProperty("status").GetString());
        Assert.Equal(result.GetProperty("specificationSha256").GetString(), specification.GetProperty("sha256").GetString());
        var plan = await client.GetFromJsonAsync<JsonElement>(url + "/implementation-plan", token);
        var approved = plan.GetProperty("plan");
        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        Assert.Equal(result.GetProperty("planSha256").GetString(), approved.GetProperty("planSha256").GetString());
        var run = (await client.GetFromJsonAsync<JsonElement>(url + "/engineering-runs/latest", token)).GetProperty("snapshot");
        Assert.Equal(result.GetProperty("runId").GetString(), run.GetProperty("run").GetProperty("id").GetString());
        Assert.Equal("Generated", run.GetProperty("run").GetProperty("state").GetString());
        var file = Assert.Single(run.GetProperty("files").EnumerateArray());
        Assert.Equal("index.html", file.GetProperty("path").GetString());
        Assert.Equal(result.GetProperty("fileSha256").GetString(), file.GetProperty("sha256").GetString());
        var archivePath = Path.Combine(Path.GetDirectoryName(report)!, "v9-product-source.zip");
        var bytes = await File.ReadAllBytesAsync(archivePath, token);
        Assert.Equal(result.GetProperty("zipSha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
        using (var archive = new ZipArchive(new MemoryStream(bytes)))
        {
            var entry = Assert.Single(archive.Entries);
            Assert.Equal("index.html", entry.FullName);
            using var reader = new StreamReader(entry.Open());
            Assert.Equal(file.GetProperty("content").GetString(), await reader.ReadToEndAsync(token));
        }
        foreach (var kind in new[] { "lead", "qa" })
        {
            var review = (await client.GetFromJsonAsync<JsonElement>(url + "/" + kind + "-reviews/latest", token)).GetProperty("snapshot");
            Assert.Equal("Reviewed", review.GetProperty("state").GetString());
            Assert.Equal(result.GetProperty(kind + "ReviewId").GetString(), review.GetProperty("id").GetString());
            Assert.Equal(result.GetProperty("runId").GetString(), review.GetProperty("runId").GetString());
        }

        var delivery = await client.GetFromJsonAsync<JsonElement>(url + "/delivery-evidence", token);
        foreach (var key in new[] { "executionEnabled", "verified", "productAccepted", "deliveryAllowed" })
        {
            Assert.False(delivery.GetProperty(key).GetBoolean());
        }

        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token);
        Assert.Empty(await db.NativePilotAttempts.ToArrayAsync(token));
        Assert.Empty(await db.M1RunIntents.ToArrayAsync(token));
        Assert.Empty(await db.SourceSmokeReceipts.ToArrayAsync(token));
        var persisted = Path.Combine(Path.GetDirectoryName(report)!, "v9-product-persisted.json");
        await File.WriteAllTextAsync(persisted, JsonSerializer.Serialize(new
        {
            projectId = project,
            deletedProjectId = deletedProject,
            specificationSha256 = specification.GetProperty("sha256").GetString(),
            planSha256 = approved.GetProperty("planSha256").GetString(),
            runId = run.GetProperty("run").GetProperty("id").GetString(),
            fileSha256 = file.GetProperty("sha256").GetString(),
            zipSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            delivery = new { verified = false, executionEnabled = false, productAccepted = false, deliveryAllowed = false },
        }), token);
    }

    private static string Required(string key) =>
        Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing owner qualification input: " + key);
}
