using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Host.Security;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class ObservatoryPolicyControlTests
{
    [Fact]
    public async Task Isolated_owner_changes_are_revision_bound_audited_and_fail_closed()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows DPAPI policy qualification.");
            return;
        }

        var token = TestContext.Current.CancellationToken;
        using var host = new TestHost
        {
            ObservatoryEnabled = true,
            QualificationServices = services =>
            {
                services.AddSingleton<IProtectedCaptureReader>(provider =>
                {
                    var contexts = provider.GetRequiredService<IDbContextFactory<AppDbContext>>();
                    var clock = provider.GetRequiredService<TimeProvider>();
                    return new EfProtectedCaptureReader(contexts, new EfObservatoryCaptureStore(contexts, clock),
                        new WindowsObservatoryKeyStore(provider.GetRequiredService<SqliteDatabase>().Directory),
                        clock, () => [TestHost.OwnerToken]);
                });
                services.AddSingleton<IObservatoryRetention>(provider => new EfObservatoryRetention(
                    provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                    provider.GetRequiredService<TimeProvider>(), 1));
                services.AddSingleton<IRecordingPolicyControl>(provider =>
                {
                    var contexts = provider.GetRequiredService<IDbContextFactory<AppDbContext>>();
                    var clock = provider.GetRequiredService<TimeProvider>();
                    return new EfRecordingPolicyControl(new EfObservatoryCaptureStore(contexts, clock),
                        new WindowsObservatoryKeyStore(provider.GetRequiredService<SqliteDatabase>().Directory));
                });
            },
        };
        var project = (await host.SeedProjectAsync()).Id;
        var other = (await host.SeedProjectAsync("Other project")).Id;
        var path = $"/api/projects/{project.Value}/observatory/recording";
        var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var store = new EfObservatoryCaptureStore(contexts, TimeProvider.System);
        var keys = new WindowsObservatoryKeyStore(host.DataDirectory);

        using var client = host.CreateAuthenticatedClient(host.Services.GetRequiredService<BrowserSessions>().Issue());
        Configure(client);
        using var owner = host.CreateAuthenticatedClient();
        Configure(owner);
        var initial = await client.GetFromJsonAsync<JsonElement>(path, token);
        Assert.True(initial.GetProperty("policyControlAvailable").GetBoolean());
        Assert.True(initial.GetProperty("purgeAvailable").GetBoolean());
        Assert.Equal(0, initial.GetProperty("revision").GetInt64());
        var enable = new { level = "Detailed", expectedRevision = 0, confirmation = $"RECORD {project.Value} 0 Detailed" };

        using var anonymous = host.CreateClient();
        Configure(anonymous);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync(path, enable, token)).StatusCode);
        using var invalid = host.CreateAuthenticatedClient(new string('f', 64));
        Configure(invalid);
        Assert.Equal(HttpStatusCode.Unauthorized, (await invalid.PutAsJsonAsync(path, enable, token)).StatusCode);
        using var wrongOrigin = host.CreateAuthenticatedClient();
        Configure(wrongOrigin);
        wrongOrigin.DefaultRequestHeaders.Remove("Origin");
        wrongOrigin.DefaultRequestHeaders.Add("Origin", "http://untrusted.invalid");
        Assert.Equal(HttpStatusCode.NotFound, (await wrongOrigin.PutAsJsonAsync(path, enable, token)).StatusCode);
        using var missingHeader = host.CreateAuthenticatedClient();
        Configure(missingHeader);
        missingHeader.DefaultRequestHeaders.Remove("X-CodingAssistant-Client");
        Assert.Equal(HttpStatusCode.NotFound, (await missingHeader.PutAsJsonAsync(path, enable, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync(path.Replace(project.Value, HexId.New(), StringComparison.Ordinal), enable, token)).StatusCode);
        Assert.False((await owner.PutAsJsonAsync(path.Replace(project.Value, other.Value, StringComparison.Ordinal), enable, token)).IsSuccessStatusCode);
        Assert.False((await owner.PutAsJsonAsync(path, new { level = "Detailed", expectedRevision = 0, confirmation = "private-canary" }, token)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(path, new { level = "0", expectedRevision = 0, confirmation = enable.confirmation }, token)).StatusCode);
        using var duplicate = new StringContent(
            "{\"level\":\"Detailed\",\"level\":\"FullProtocol\",\"expectedRevision\":0,\"confirmation\":\"private-canary\"}",
            Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsync(path, duplicate, token)).StatusCode);
        using var oversized = new StringContent(new string('x', 1025), Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsync(path, oversized, token)).StatusCode);

        // Missing keys do not create a key or commit consent.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PutAsJsonAsync(path, enable, token)).StatusCode);
        Assert.False(File.Exists(Path.Combine(host.DataDirectory, WindowsObservatoryKeyStore.FileName)));
        Assert.Equal(RecordingPolicy.Default(project), await store.ReadPolicyAsync(project, token));
        Assert.Equal(0, await AuditCountAsync());
        keys.Create();

        // A durable audit write failure must roll back the policy itself.
        await SetAuditFailureAsync(true);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PutAsJsonAsync(path, enable, token)).StatusCode);
        Assert.Equal(RecordingPolicy.Default(project), await store.ReadPolicyAsync(project, token));
        Assert.Equal(0, await AuditCountAsync());
        await SetAuditFailureAsync(false);

        using var enabled = await client.PutAsJsonAsync(path, enable, token);
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        Assert.True(enabled.Headers.CacheControl?.NoStore);
        var policy = await store.ReadPolicyAsync(project, token);
        Assert.Equal(1, policy.Revision);
        Assert.Equal(RecordingLevel.Detailed, policy.Level);
        Assert.Equal(1, await AuditCountAsync());
        Assert.False((await owner.PutAsJsonAsync(path, enable, token)).IsSuccessStatusCode);
        Assert.Equal(1, await AuditCountAsync());

        // Authorization lost at the final commit check: neither audit nor policy survives.
        var checks = 0;
        await Assert.ThrowsAsync<CodingAssistant.Domain.DomainException>(() =>
            store.ChangePolicyAsync(project, 1, RecordingLevel.FullProtocol, policy.ConfirmationFor(RecordingLevel.FullProtocol),
                true, token, () => ++checks == 1));
        Assert.Equal(policy, await store.ReadPolicyAsync(project, token));
        Assert.Equal(1, await AuditCountAsync());

        var full = new { level = "FullProtocol", expectedRevision = 1, confirmation = policy.ConfirmationFor(RecordingLevel.FullProtocol) };
        var contenders = await Task.WhenAll(
            Task.Run(() => client.PutAsJsonAsync(path, full, token), token),
            Task.Run(() => owner.PutAsJsonAsync(path, full, token), token));
        Assert.Single(contenders, response => response.StatusCode == HttpStatusCode.OK);
        foreach (var response in contenders)
        {
            response.Dispose();
        }

        var current = await store.ReadPolicyAsync(project, token);
        Assert.Equal(2, current.Revision);
        Assert.Equal(RecordingLevel.FullProtocol, current.Level);
        Assert.Equal(2, await AuditCountAsync());
        Assert.False((await owner.PostAsJsonAsync(path + "/purge", new
        {
            expectedRevision = 2,
            confirmation = $"PURGE {project.Value} 2",
        }, token)).IsSuccessStatusCode);
        Assert.Equal(current, await store.ReadPolicyAsync(project, token));
        Assert.Equal(2, await AuditCountAsync());

        // Revoke works without the key, and does not alter other projects or create captures.
        File.Delete(Path.Combine(host.DataDirectory, WindowsObservatoryKeyStore.FileName));
        using var revoked = await owner.PutAsJsonAsync(path, new
        {
            level = "Operational",
            expectedRevision = 2,
            confirmation = current.ConfirmationFor(RecordingLevel.Operational),
        }, token);
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        var final = await store.ReadPolicyAsync(project, token);
        Assert.Equal(3, final.Revision);
        Assert.Equal(RecordingLevel.Operational, final.Level);
        Assert.Equal(RecordingPolicy.Default(other), await store.ReadPolicyAsync(other, token));
        await using var db = await contexts.CreateDbContextAsync(token);
        Assert.Empty(await db.ObservatoryCaptures.ToListAsync(token));
        var audits = await db.ActivityEvents.AsNoTracking().Where(row => row.ProjectId == project &&
            row.Kind == "ObservatoryRecordingPolicyChanged").OrderBy(row => row.Sequence).ToListAsync(token);
        Assert.Equal(3, audits.Count);
        for (var index = 0; index < audits.Count; index++)
        {
            using var payload = JsonDocument.Parse(audits[index].PayloadJson);
            Assert.Equal(index, payload.RootElement.GetProperty("previousRevision").GetInt64());
            Assert.Equal(index + 1, payload.RootElement.GetProperty("revision").GetInt64());
            Assert.Equal(4, payload.RootElement.EnumerateObject().Count());
        }

        // Seed historical fixture envelopes explicitly; the owner API never creates them.
        // Another project has its own retained records and must remain untouched.
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            var now = DateTimeOffset.UtcNow;
            byte[] payload = [1];
            foreach (var id in new[] { project, project, other })
            {
                var identity = new CaptureIdentity(id, HexId.New(), HexId.New(), 1, null, 1,
                    RecordingLevel.Detailed, CaptureClassification.Response, now, now.AddDays(7), false, false, payload.Length);
                db.ObservatoryCaptures.Add(new ObservatoryCaptureRow(identity, ObservatoryCaptureCipher.Encrypt(identity, payload, key)));
                db.ObservatoryCaptureMetadata.Add(new ObservatoryCaptureMetadataRow(identity));
            }

            await db.SaveChangesAsync(token);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        var purgePath = path + "/purge";
        var request = new { expectedRevision = 3, confirmation = $"PURGE {project.Value} 3" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(purgePath, request, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await wrongOrigin.PostAsJsonAsync(purgePath, request, token)).StatusCode);
        Assert.False((await owner.PostAsJsonAsync(purgePath.Replace(project.Value, other.Value, StringComparison.Ordinal), request, token)).IsSuccessStatusCode);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER fixture_purge_audit_failure BEFORE INSERT ON activity_events
            WHEN NEW.kind = 'ObservatoryProtectedPurge'
            BEGIN SELECT RAISE(ABORT, 'fixture audit unavailable'); END;
            """, token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await owner.PostAsJsonAsync(purgePath, request, token)).StatusCode);
        Assert.Equal(3, (await store.ReadPolicyAsync(project, token)).Revision);
        Assert.Equal(2, await db.ObservatoryCaptures.CountAsync(row => row.ProjectId == project, token));
        Assert.Equal(2, await db.ObservatoryCaptureMetadata.CountAsync(row => row.ProjectId == project, token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fixture_purge_audit_failure;", token);

        // A stale or replayed confirmation cannot silently delete another batch.
        using var purged = await owner.PostAsJsonAsync(purgePath, request, token);
        Assert.Equal(HttpStatusCode.OK, purged.StatusCode);
        Assert.True(purged.Headers.CacheControl?.NoStore);
        var result = await purged.Content.ReadFromJsonAsync<JsonElement>(token);
        Assert.Equal(4, result.GetProperty("revision").GetInt64());
        Assert.Equal(1, result.GetProperty("contentRemoved").GetInt32());
        Assert.Equal(1, result.GetProperty("metadataRemoved").GetInt32());
        Assert.True(result.GetProperty("hasMore").GetBoolean());
        Assert.False((await owner.PostAsJsonAsync(purgePath, request, token)).IsSuccessStatusCode);
        using var last = await owner.PostAsJsonAsync(purgePath, new
        {
            expectedRevision = 4,
            confirmation = $"PURGE {project.Value} 4",
        }, token);
        Assert.Equal(HttpStatusCode.OK, last.StatusCode);
        Assert.False((await last.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("hasMore").GetBoolean());
        Assert.Equal(0, await db.ObservatoryCaptures.CountAsync(row => row.ProjectId == project, token));
        Assert.Equal(0, await db.ObservatoryCaptureMetadata.CountAsync(row => row.ProjectId == project, token));
        Assert.Equal(1, await db.ObservatoryCaptures.CountAsync(row => row.ProjectId == other, token));
        Assert.Equal(1, await db.ObservatoryCaptureMetadata.CountAsync(row => row.ProjectId == other, token));
        Assert.Equal(2, await db.ActivityEvents.CountAsync(row => row.ProjectId == project &&
            row.Kind == "ObservatoryProtectedPurge", token));
        Assert.Equal(5, await AuditCountAsync());

        Assert.DoesNotContain(host.Logs.Entries, entry => entry.Contains("private-canary", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Entries, entry => entry.Contains(enable.confirmation, StringComparison.Ordinal));

        async Task<int> AuditCountAsync()
        {
            await using var context = await contexts.CreateDbContextAsync(token);
            return await context.ActivityEvents.CountAsync(row => row.ProjectId == project &&
                row.Kind == "ObservatoryRecordingPolicyChanged", token);
        }

        async Task SetAuditFailureAsync(bool enabled)
        {
            await using var context = await contexts.CreateDbContextAsync(token);
            if (enabled)
            {
                await context.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER fixture_policy_audit_failure BEFORE INSERT ON activity_events
                    WHEN NEW.kind = 'ObservatoryRecordingPolicyChanged'
                    BEGIN SELECT RAISE(ABORT, 'fixture audit unavailable'); END;
                    """, token);
            }
            else
            {
                await context.Database.ExecuteSqlRawAsync("DROP TRIGGER fixture_policy_audit_failure;", token);
            }
        }
    }

    private static void Configure(HttpClient client)
    {
        client.BaseAddress = new Uri("http://127.0.0.1:12345");
        client.DefaultRequestHeaders.Add("Origin", "http://127.0.0.1:12345");
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
        client.DefaultRequestHeaders.Add("X-CodingAssistant-Client", "observatory-recording");
    }
}
