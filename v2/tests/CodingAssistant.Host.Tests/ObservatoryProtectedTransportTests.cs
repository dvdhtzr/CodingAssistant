using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Host.Security;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

[Collection("Protected capture lifecycle")]
public sealed class ObservatoryProtectedTransportTests
{
    [Theory]
    [InlineData(RecordingLevel.Operational, "Normal")]
    [InlineData(RecordingLevel.Detailed, "Normal")]
    [InlineData(RecordingLevel.FullProtocol, "Normal")]
    [InlineData(RecordingLevel.FullProtocol, "MissingKey")]
    [InlineData(RecordingLevel.FullProtocol, "StorageFailure")]
    [InlineData(RecordingLevel.FullProtocol, "QuotaExhausted")]
    [InlineData(RecordingLevel.FullProtocol, "Revoke")]
    [InlineData(RecordingLevel.Operational, "LateConsent")]
    [InlineData(RecordingLevel.Detailed, "Readback")]
    [InlineData(RecordingLevel.FullProtocol, "Readback")]
    public async Task Protected_transport_fixture_retains_only_sanitized_exact_rounds(RecordingLevel level, string scenario)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows DPAPI protected transport fixture.");
            return;
        }

        var token = TestContext.Current.CancellationToken;
        Func<int, CancellationToken, Task>? changeConsent = null;
        var captureTimings = new ProtectedCaptureTestDiagnostics();
        IReadOnlyList<string> readSecrets = [TestHost.OwnerToken, "private-canary"];
        using var host = new TestHost
        {
            ObservatoryEnabled = true,
            QualificationChatFactory = (setup, logs) => new ObservatoryOverheadAcceptanceTests.FixtureChat(setup, logs,
                (round, cancellation) => changeConsent?.Invoke(round, cancellation) ?? Task.CompletedTask),
            QualificationServices = services =>
            {
                services.AddSingleton<IProtectedRoundCapture>(provider =>
                {
                    var contexts = provider.GetRequiredService<IDbContextFactory<AppDbContext>>();
                    var clock = provider.GetRequiredService<TimeProvider>();
                    var store = scenario == "QuotaExhausted"
                        ? new EfObservatoryCaptureStore(contexts, clock, projectByteLimit: 1)
                        : new EfObservatoryCaptureStore(contexts, clock);
                    var association = new CaptureAssociation(provider.GetRequiredService<IObservatoryHistoryReader>());
                    var keys = new WindowsObservatoryKeyStore(provider.GetRequiredService<SqliteDatabase>().Directory);
                    return new EfProtectedRoundCapture(contexts, store, association, keys, clock,
                        () => [TestHost.OwnerToken, "private-canary"]);
                });
                captureTimings.Install(services);
                if (scenario == "Readback")
                {
                    services.AddSingleton<IProtectedCaptureReader>(provider =>
                    {
                        var contexts = provider.GetRequiredService<IDbContextFactory<AppDbContext>>();
                        var clock = provider.GetRequiredService<TimeProvider>();
                        var store = new EfObservatoryCaptureStore(contexts, clock);
                        var keys = new WindowsObservatoryKeyStore(provider.GetRequiredService<SqliteDatabase>().Directory);
                        return new EfProtectedCaptureReader(contexts, store, keys, clock, () => readSecrets);
                    });
                    services.AddSingleton<IObservatoryDiagnosticAccess>(provider =>
                        (IObservatoryDiagnosticAccess)provider.GetRequiredService<IProtectedCaptureReader>());
                }
            },
        };
        host.Chat.PlanReply = ScriptedChat.TwoTaskPlan;
        var (client, url, version, sha) = await ApprovedAsync(host);
        using var authenticated = client;
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var plan = await PlanAsync(client, url, version, sha);
        var project = ProjectId.Parse(url.Split('/')[^1]);
        var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var store = new EfObservatoryCaptureStore(contexts, TimeProvider.System);
        var keys = new WindowsObservatoryKeyStore(host.DataDirectory);
        if (level != RecordingLevel.Operational)
        {
            if (scenario != "MissingKey")
            {
                keys.Create();
            }

            var initial = await store.ReadPolicyAsync(project, token);
            await store.ChangePolicyAsync(project, 0, level, initial.ConfirmationFor(level), true, token);
        }

        if (scenario == "StorageFailure")
        {
            await using var faultDb = await contexts.CreateDbContextAsync(token);
            await faultDb.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fixture_capture_failure BEFORE INSERT ON observatory_capture_metadata
                BEGIN SELECT RAISE(ABORT, 'fixture storage unavailable'); END;
                """, token);
        }
        else if (scenario == "Revoke")
        {
            changeConsent = async (round, cancellation) =>
            {
                if (round == 1)
                {
                    var current = await store.ReadPolicyAsync(project, cancellation);
                    await store.ChangePolicyAsync(project, current.Revision, RecordingLevel.Operational,
                        current.ConfirmationFor(RecordingLevel.Operational), false, cancellation);
                }
            };
        }
        else if (scenario == "LateConsent")
        {
            keys.Create();
            changeConsent = async (round, cancellation) =>
            {
                // Second invocation's first request is already in flight. Its subsequent
                // consultation/correction rounds must not capture earlier context.
                if (round == 2)
                {
                    var current = await store.ReadPolicyAsync(project, cancellation);
                    await store.ChangePolicyAsync(project, current.Revision, RecordingLevel.FullProtocol,
                        current.ConfirmationFor(RecordingLevel.FullProtocol), true, cancellation);
                }
            };
        }

        using var started = await client.PostAsJsonAsync(url + "/engineering-runs", new
        {
            planRevision = 1,
            planSha256 = plan.GetProperty("planSha256").GetString(),
        }, token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("run").GetProperty("id").GetString()!;
        await using var db = await contexts.CreateDbContextAsync(token);
        var run = await db.EngineeringRuns.AsNoTracking().SingleAsync(r => r.Id == runId, token);
        var job = run.JobId ?? throw new InvalidOperationException("Missing engineering job.");
        await host.Services.GetRequiredService<IJobQueue>().WaitAsync(job, token).WaitAsync(TimeSpan.FromSeconds(30), token);
        var completed = await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{runId}", token);
        Assert.Equal("Generated", completed.GetProperty("run").GetProperty("state").GetString());
        Assert.Equal(2, await db.EngineeringSourceWrites.CountAsync(w => w.RunId == runId, token));
        var rows = await db.ObservatoryCaptures.AsNoTracking().Where(c => c.ProjectId == project).ToListAsync(token);
        var events = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == project &&
            e.Kind == "ObservatoryInvocationObserved").ToListAsync(token);
        Assert.Equal(23, events.Count);
        Assert.All(events, row => Assert.DoesNotContain("private-canary", row.PayloadJson, StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Entries, entry => entry.Contains("private-canary", StringComparison.Ordinal));
        if (level == RecordingLevel.Operational || scenario is not ("Normal" or "Readback"))
        {
            Assert.Empty(rows);
            Assert.Empty(await db.ObservatoryCaptureMetadata.Where(c => c.ProjectId == project).ToListAsync(token));
            Assert.Equal(scenario is "Revoke" or "LateConsent" or "StorageFailure" or "QuotaExhausted",
                File.Exists(Path.Combine(host.DataDirectory, WindowsObservatoryKeyStore.FileName)));
            return;
        }

        var responseCount = rows.Count(c => c.Classification == CaptureClassification.Response);
        Assert.True(responseCount == 4,
            $"Expected 4 response captures, actual {responseCount}. " +
            captureTimings.Describe(rows.Select(row =>
                $"{row.InvocationId}/{row.Round}/{row.Classification}/{row.ConsultationOrdinal}")));
        Assert.Equal(4, rows.Count(c => c.Classification == CaptureClassification.Instructions));
        Assert.Equal(4, rows.Count(c => c.Classification == CaptureClassification.Context));
        Assert.Single(rows, c => c.Classification == CaptureClassification.AtlasArguments && c.ConsultationOrdinal == 1);
        Assert.Single(rows, c => c.Classification == CaptureClassification.AtlasResult && c.ConsultationOrdinal == 1);
        Assert.All(rows, row => Assert.Equal(level, row.Level));
        if (level == RecordingLevel.FullProtocol)
        {
            Assert.Equal(4, rows.Count(c => c.Classification == CaptureClassification.ProviderRequest));
            Assert.Equal(4, rows.Count(c => c.Classification == CaptureClassification.ProviderResponse));
        }
        else
        {
            Assert.DoesNotContain(rows, row => row.Classification is CaptureClassification.ProviderRequest or CaptureClassification.ProviderResponse);
        }

        string? safeResponseId = null;
        var key = keys.Open();
        try
        {
            var safeAnswers = new List<string>();
            var usefulContext = false;
            var omittedResponses = 0;
            var omittedAtlasArguments = false;
            var actualAtlasResult = false;
            foreach (var row in rows)
            {
                var identity = row.Identity();
                var round = events.Where(e => e.ReferenceId == identity.InvocationId)
                    .Select(e => JsonSerializer.Deserialize<JsonElement>(e.PayloadJson))
                    .Single(e => e.GetProperty("round").GetInt32() == identity.Round &&
                        e.GetProperty("stage").GetString() == "LeaseLinked");
                var lease = round.GetProperty("leaseId").GetString()!;
                var association = new CaptureAssociation(host.Services.GetRequiredService<IObservatoryHistoryReader>());
                Assert.NotNull(await association.ResolveAsync(identity, lease, token));
                var clear = ObservatoryCaptureCipher.Decrypt(identity, row.Envelope(), key);
                try
                {
                    var text = Encoding.UTF8.GetString(clear);
                    Assert.DoesNotContain("private-canary", text, StringComparison.Ordinal);
                    Assert.DoesNotContain(TestHost.OwnerToken, text, StringComparison.Ordinal);
                    using var document = JsonDocument.Parse(clear);
                    var root = document.RootElement;
                    if (row.Classification == CaptureClassification.Response)
                    {
                        if (root.TryGetProperty("segments", out var segments))
                        {
                            safeAnswers.Add(segments[0].GetString()!);
                            if (segments[0].GetString() == ScriptedChat.Implementation.Trim())
                            {
                                safeResponseId = row.Id;
                            }
                        }
                        else
                        {
                            Assert.True(root.GetProperty("omitted").GetBoolean());
                            Assert.True(row.Redacted);
                            omittedResponses++;
                        }
                    }
                    else if (row.Classification == CaptureClassification.Context && root.TryGetProperty("messages", out var messages))
                    {
                        usefulContext |= messages.EnumerateArray().Any(message =>
                            !message.GetProperty("omitted").GetBoolean() &&
                            (message.GetProperty("content").GetString() ?? "").StartsWith("PROJECT OBJECTIVE (data):", StringComparison.Ordinal));
                    }
                    else if (row.Classification == CaptureClassification.AtlasArguments)
                    {
                        omittedAtlasArguments = root.GetProperty("omitted").GetBoolean();
                    }
                    else if (row.Classification == CaptureClassification.AtlasResult)
                    {
                        Assert.True(root.TryGetProperty("name", out var tool), "Expected actual sanitized Atlas result, not an omission.");
                        actualAtlasResult = tool.GetString() == "atlas.find_symbols" &&
                            root.GetProperty("resultCount").GetInt32() == 0;
                        Assert.Equal(JsonValueKind.Array, root.GetProperty("symbols").ValueKind);
                        Assert.False(root.TryGetProperty("sourceRevision", out _));
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(clear);
                }
            }

            Assert.Contains(ScriptedChat.Implementation.Trim(), safeAnswers);
            Assert.Contains(ScriptedChat.AppReply.Trim(), safeAnswers);
            Assert.Equal(2, omittedResponses);
            Assert.True(usefulContext);
            Assert.True(omittedAtlasArguments);
            Assert.True(actualAtlasResult);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        if (scenario == "Readback")
        {
            Assert.NotNull(safeResponseId);
            await QualifyReadbackAsync(host, project, level, rows, safeResponseId,
                value => readSecrets = value, token);
            return;
        }

        // Capture-only qualification registration does not unlock any public API.
        var status = await client.GetFromJsonAsync<JsonElement>(url + "/observatory/recording", token);
        Assert.False(status.GetProperty("protectedCaptureAvailable").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url + "/observatory/captures/" + rows[0].Id, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url + "/observatory/invocations/" +
            rows[0].InvocationId + "/captures?revision=1", token)).StatusCode);
    }

    private static async Task QualifyReadbackAsync(TestHost host, ProjectId project, RecordingLevel level,
        List<ObservatoryCaptureRow> rows, string safeResponseId, Action<IReadOnlyList<string>> updateSecrets,
        CancellationToken cancellation)
    {
        using var client = host.CreateAuthenticatedClient();
        client.BaseAddress = new Uri("http://127.0.0.1:12345");
        client.DefaultRequestHeaders.Add("Origin", "http://127.0.0.1:12345");
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
        var projectPath = $"/api/projects/{project.Value}/observatory";
        var status = await client.GetFromJsonAsync<JsonElement>(projectPath + "/recording", cancellation);
        Assert.True(status.GetProperty("protectedCaptureAvailable").GetBoolean());
        Assert.Equal("QualificationOnly", status.GetProperty("reason").GetString());
        Assert.Equal(1, status.GetProperty("revision").GetInt64());
        var keys = new WindowsObservatoryKeyStore(host.DataDirectory);
        var key = keys.Open();
        try
        {
            foreach (var invocation in rows.GroupBy(row => row.InvocationId))
            {
                var path = projectPath + "/invocations/" + invocation.Key + "/captures";
                using var listResponse = await client.GetAsync(path + "?revision=1", cancellation);
                Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
                Assert.True(listResponse.Headers.CacheControl?.NoStore);
                var listText = await listResponse.Content.ReadAsStringAsync(cancellation);
                Assert.DoesNotContain("segments", listText, StringComparison.Ordinal);
                Assert.DoesNotContain("ciphertext", listText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("private-canary", listText, StringComparison.Ordinal);
                using var list = JsonDocument.Parse(listText);
                Assert.Equal(project.Value, list.RootElement.GetProperty("projectId").GetString());
                Assert.Equal(invocation.Key, list.RootElement.GetProperty("invocationId").GetString());
                Assert.False(list.RootElement.GetProperty("hasMore").GetBoolean());
                Assert.Equal(invocation.Select(row => row.Id).Order(),
                    list.RootElement.GetProperty("captures").EnumerateArray()
                        .Select(row => row.GetProperty("captureId").GetString()!).Order());

                foreach (var row in invocation)
                {
                    using var response = await client.GetAsync(path + "/" + row.Id + "?revision=1", cancellation);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    Assert.True(response.Headers.CacheControl?.NoStore);
                    var responseText = await response.Content.ReadAsStringAsync(cancellation);
                    Assert.DoesNotContain("private-canary", responseText, StringComparison.Ordinal);
                    Assert.DoesNotContain(TestHost.OwnerToken, responseText, StringComparison.Ordinal);
                    using var document = JsonDocument.Parse(responseText);
                    Assert.Equal(project.Value, document.RootElement.GetProperty("projectId").GetString());
                    Assert.Equal(row.Id, document.RootElement.GetProperty("capture").GetProperty("captureId").GetString());
                    var clear = ObservatoryCaptureCipher.Decrypt(row.Identity(), row.Envelope(), key);
                    try
                    {
                        using var expected = JsonDocument.Parse(clear);
                        Assert.True(JsonElement.DeepEquals(expected.RootElement, document.RootElement.GetProperty("content")));
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(clear);
                    }
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        var selected = rows.Single(row => row.Id == safeResponseId);
        var selectedPath = projectPath + "/invocations/" + selected.InvocationId + "/captures";
        var detail = selectedPath + "/" + selected.Id + "?revision=1";
        using var anonymous = host.CreateClient();
        anonymous.BaseAddress = client.BaseAddress;
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(detail, cancellation)).StatusCode);
        using var invalid = host.CreateAuthenticatedClient(new string('f', 64));
        invalid.BaseAddress = client.BaseAddress;
        Assert.Equal(HttpStatusCode.Unauthorized, (await invalid.GetAsync(detail, cancellation)).StatusCode);
        var sessions = host.Services.GetRequiredService<BrowserSessions>();
        using var browser = host.CreateAuthenticatedClient(sessions.Issue());
        browser.BaseAddress = client.BaseAddress;
        browser.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(detail, cancellation)).StatusCode);
        var expiredSessions = new BrowserSessions(host.Services.GetRequiredService<OwnerToken>().Key,
            new ReadbackClock(DateTimeOffset.UtcNow.AddDays(-1)));
        using var expiredBrowser = host.CreateAuthenticatedClient(expiredSessions.Issue());
        expiredBrowser.BaseAddress = client.BaseAddress;
        Assert.Equal(HttpStatusCode.Unauthorized, (await expiredBrowser.GetAsync(detail, cancellation)).StatusCode);
        using var wrongOrigin = host.CreateAuthenticatedClient();
        wrongOrigin.BaseAddress = client.BaseAddress;
        wrongOrigin.DefaultRequestHeaders.Add("Origin", "http://untrusted.invalid");
        wrongOrigin.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.NotFound, (await wrongOrigin.GetAsync(detail, cancellation)).StatusCode);
        using var wrongHost = host.CreateAuthenticatedClient();
        Assert.Equal(HttpStatusCode.NotFound, (await wrongHost.GetAsync(detail, cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(selectedPath + "/" + selected.Id, cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(selectedPath + "/" + selected.Id + "?revision=2", cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(selectedPath + "/" + HexId.New() + "?revision=1", cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(detail.Replace(selected.InvocationId, HexId.New(), StringComparison.Ordinal), cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(detail.Replace(project.Value, HexId.New(), StringComparison.Ordinal), cancellation)).StatusCode);

        var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var store = new EfObservatoryCaptureStore(contexts, TimeProvider.System);
        var other = await host.SeedProjectAsync("Other project");
        var otherPolicy = await store.ReadPolicyAsync(other.Id, cancellation);
        await store.ChangePolicyAsync(other.Id, 0, level, otherPolicy.ConfirmationFor(level), true, cancellation);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(detail.Replace(project.Value, other.Id.Value, StringComparison.Ordinal), cancellation)).StatusCode);

        // A receipt must exist before releasing content. Reject readback if the durable audit cannot be saved.
        await using (var auditDb = await contexts.CreateDbContextAsync(cancellation))
        {
            var receipts = await auditDb.ActivityEvents.AsNoTracking().Where(row => row.ProjectId == project &&
                row.Kind == "ObservatoryProtectedReadAdmitted").ToListAsync(cancellation);
            Assert.Equal(rows.Count + rows.Select(row => row.InvocationId).Distinct().Count() + 1, receipts.Count);
            Assert.All(receipts, receipt =>
            {
                Assert.DoesNotContain("private-canary", receipt.PayloadJson, StringComparison.Ordinal);
                Assert.DoesNotContain("segments", receipt.PayloadJson, StringComparison.Ordinal);
                using var payload = JsonDocument.Parse(receipt.PayloadJson);
                Assert.Equal(4, payload.RootElement.EnumerateObject().Count());
                Assert.Equal(1, payload.RootElement.GetProperty("revision").GetInt64());
            });
            await auditDb.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fixture_read_audit_failure BEFORE INSERT ON activity_events
                WHEN NEW.kind = 'ObservatoryProtectedReadAdmitted'
                BEGIN SELECT RAISE(ABORT, 'fixture audit unavailable'); END;
                """, cancellation);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(detail, cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(selectedPath + "?revision=1", cancellation)).StatusCode);
        await using (var auditDb = await contexts.CreateDbContextAsync(cancellation))
        {
            await auditDb.Database.ExecuteSqlRawAsync("DROP TRIGGER fixture_read_audit_failure;", cancellation);
        }

        await QualifyExportAsync(host, client, project, selected, rows, contexts, cancellation);

        // Newly known secrets must be rechecked even when ciphertext and original consent remain valid.
        updateSecrets([TestHost.OwnerToken, "private-canary", "Creates the notes page entry point."]);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(detail, cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(
            projectPath + "/invocations/" + selected.InvocationId + "/exports", ExportRequest(project, selected, true), cancellation)).StatusCode);
        updateSecrets([TestHost.OwnerToken, "private-canary"]);

        // Simulate expiry after decryption and during the second sanitizer pass. The
        // delivery callback must not be invoked, even though initial admission succeeded.
        var clock = new ReadbackClock(selected.CreatedUtc);
        var expiringReader = new EfProtectedCaptureReader(contexts, store, keys, clock, () =>
        {
            clock.Now = selected.ExpiresUtc;
            return [TestHost.OwnerToken, "private-canary"];
        });
        Assert.False(await expiringReader.ReadAsync(project, selected.InvocationId, selected.Id, 1,
            (_, _) => throw new InvalidOperationException("Expired content reached delivery."), cancellation));

        // Independently construct an authenticated but already expired fixture envelope.
        var expiry = DateTimeOffset.UtcNow.AddMinutes(-1);
        var expired = selected.Identity() with { CaptureId = HexId.New(), CreatedUtc = expiry.AddDays(-1), ExpiresUtc = expiry };
        key = keys.Open();
        try
        {
            var clear = ObservatoryCaptureCipher.Decrypt(selected.Identity(), selected.Envelope(), key);
            try
            {
                await using var db = await contexts.CreateDbContextAsync(cancellation);
                db.ObservatoryCaptures.Add(new ObservatoryCaptureRow(expired, ObservatoryCaptureCipher.Encrypt(expired, clear, key)));
                db.ObservatoryCaptureMetadata.Add(new ObservatoryCaptureMetadataRow(expired));
                await db.SaveChangesAsync(cancellation);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(clear);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(selectedPath + "/" + expired.CaptureId + "?revision=1", cancellation)).StatusCode);
        var currentList = await client.GetFromJsonAsync<JsonElement>(selectedPath + "?revision=1", cancellation);
        Assert.DoesNotContain(currentList.GetProperty("captures").EnumerateArray(),
            row => row.GetProperty("captureId").GetString() == expired.CaptureId);

        var inventoryPath = projectPath + "/invocations/" + selected.InvocationId + "/inventory?revision=1";
        var retainedInventory = await client.GetFromJsonAsync<DiagnosticInventory>(inventoryPath, cancellation);
        Assert.NotNull(retainedInventory);
        Assert.Contains(retainedInventory.Captures, entry => entry.Capture.CaptureId == expired.CaptureId);
        _ = await new EfObservatoryRetention(contexts, TimeProvider.System).CleanupAsync(cancellation);
        var afterCleanup = await client.GetFromJsonAsync<DiagnosticInventory>(inventoryPath, cancellation);
        Assert.NotNull(afterCleanup);
        Assert.Contains(afterCleanup.Captures, entry => entry.Capture.CaptureId == expired.CaptureId);
        await using (var expiredDb = await contexts.CreateDbContextAsync(cancellation))
        {
            Assert.False(await expiredDb.ObservatoryCaptures.AnyAsync(row => row.Id == expired.CaptureId, cancellation));
        }

        var expiredExport = new
        {
            revision = 1,
            mode = "Content",
            captureId = expired.CaptureId,
            confirmation = $"EXPORT {project.Value} {expired.InvocationId} 1 CONTENT {expired.CaptureId}",
        };
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(projectPath + "/invocations/" + expired.InvocationId + "/exports",
            expiredExport, cancellation)).StatusCode);

        // A missing key must never be silently regenerated during readback.
        var keyPath = Path.Combine(host.DataDirectory, WindowsObservatoryKeyStore.FileName);
        var backup = keyPath + ".fixture-backup";
        File.Move(keyPath, backup);
        try
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(detail, cancellation)).StatusCode);
            Assert.False(File.Exists(keyPath));
        }
        finally
        {
            File.Move(backup, keyPath);
        }

        await using (var db = await contexts.CreateDbContextAsync(cancellation))
        {
            var badTag = selected.Tag.ToArray();
            badTag[0] ^= 1;
            Assert.Equal(1, await db.ObservatoryCaptures.Where(row => row.ProjectId == project && row.Id == selected.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Tag, badTag), cancellation));
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(detail, cancellation)).StatusCode);
        var policy = await store.ReadPolicyAsync(project, cancellation);
        var intact = rows.First(row => row.Id != selected.Id);
        var reader = host.Services.GetRequiredService<IProtectedCaptureReader>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = Task.Run(() => reader.ReadAsync(project, intact.InvocationId, intact.Id, 1, async (_, token) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return true;
        }, cancellation), cancellation);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
        var revokeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revoke = Task.Run(async () =>
        {
            revokeStarted.TrySetResult();
            await store.ChangePolicyAsync(project, policy.Revision, RecordingLevel.Operational,
                policy.ConfirmationFor(RecordingLevel.Operational), false, cancellation);
        }, cancellation);
        try
        {
            await revokeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
            // A competing writer must not complete while the read delivery reservation is held.
            Assert.NotSame(revoke, await Task.WhenAny(revoke, Task.Delay(100, cancellation)));
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.True(await read.WaitAsync(TimeSpan.FromSeconds(10), cancellation));
        await revoke.WaitAsync(TimeSpan.FromSeconds(10), cancellation);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(selectedPath + "?revision=1", cancellation)).StatusCode);
        var intactPath = projectPath + "/invocations/" + intact.InvocationId + "/captures/" + intact.Id + "?revision=1";
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(intactPath, cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(inventoryPath, cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(projectPath + "/invocations/" + intact.InvocationId + "/exports",
            ExportRequest(project, intact, true), cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(projectPath + "/invocations/" + intact.InvocationId + "/exports",
            ExportRequest(project, intact, false), cancellation)).StatusCode);
        var revokedStatus = await client.GetFromJsonAsync<JsonElement>(projectPath + "/recording", cancellation);
        Assert.False(revokedStatus.GetProperty("protectedCaptureAvailable").GetBoolean());
        Assert.Equal("NoCurrentConsent", revokedStatus.GetProperty("reason").GetString());
        Assert.Contains(host.Logs.Entries, entry => entry.Contains("Protected capture delivery admitted", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Entries, entry => entry.Contains("Creates the notes page entry point.", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Entries, entry => entry.Contains("private-canary", StringComparison.Ordinal));
    }

    private static object ExportRequest(ProjectId project, ObservatoryCaptureRow row, bool content) => new
    {
        revision = row.PolicyRevision,
        mode = content ? "Content" : "Metadata",
        captureId = content ? row.Id : null,
        confirmation = $"EXPORT {project.Value} {row.InvocationId} {row.PolicyRevision} " + (content ? $"CONTENT {row.Id}" : "METADATA"),
    };

    private static async Task QualifyExportAsync(TestHost host, HttpClient client, ProjectId project, ObservatoryCaptureRow selected,
        List<ObservatoryCaptureRow> rows, IDbContextFactory<AppDbContext> contexts, CancellationToken cancellation)
    {
        var root = $"/api/projects/{project.Value}/observatory/invocations/{selected.InvocationId}";
        var inventoryPath = root + "/inventory?revision=1";
        var exportPath = root + "/exports";
        client.DefaultRequestHeaders.Add("X-CodingAssistant-Client", "observatory-recording");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(root + "/inventory?revision=2", cancellation)).StatusCode);
        using var anonymous = host.CreateClient();
        anonymous.BaseAddress = client.BaseAddress;
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(exportPath, ExportRequest(project, selected, false), cancellation)).StatusCode);
        using var wrong = host.CreateAuthenticatedClient();
        wrong.BaseAddress = client.BaseAddress;
        wrong.DefaultRequestHeaders.Add("Origin", "http://untrusted.invalid");
        wrong.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
        wrong.DefaultRequestHeaders.Add("X-CodingAssistant-Client", "observatory-recording");
        Assert.Equal(HttpStatusCode.NotFound, (await wrong.PostAsJsonAsync(exportPath, ExportRequest(project, selected, true), cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(exportPath.Replace(project.Value, HexId.New(), StringComparison.Ordinal),
            ExportRequest(project, selected, true), cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(exportPath, new
        {
            revision = 1,
            mode = "Content",
            captureId = selected.Id,
            confirmation = "incorrect",
        }, cancellation)).StatusCode);
        using var inventoryResponse = await client.GetAsync(inventoryPath, cancellation);
        Assert.Equal(HttpStatusCode.OK, inventoryResponse.StatusCode);
        Assert.True(inventoryResponse.Headers.CacheControl?.NoStore);
        var inventory = await inventoryResponse.Content.ReadFromJsonAsync<DiagnosticInventory>(cancellation);
        Assert.NotNull(inventory);
        Assert.Equal(rows.Where(row => row.InvocationId == selected.InvocationId).Select(row => row.Id).Order(),
            inventory.Captures.Select(entry => entry.Capture.CaptureId).Order());

        using var metadataExport = await client.PostAsJsonAsync(exportPath, ExportRequest(project, selected, false), cancellation);
        Assert.Equal(HttpStatusCode.OK, metadataExport.StatusCode);
        Assert.Equal("attachment", metadataExport.Content.Headers.ContentDisposition?.DispositionType);
        Assert.True(metadataExport.Headers.CacheControl?.NoStore);
        var metadataText = await metadataExport.Content.ReadAsStringAsync(cancellation);
        Assert.DoesNotContain("\"content\"", metadataText, StringComparison.Ordinal);
        Assert.DoesNotContain("private-canary", metadataText, StringComparison.Ordinal);
        using var metadataDocument = JsonDocument.Parse(metadataText);
        Assert.Equal(inventory.Captures.Count, metadataDocument.RootElement.GetProperty("captures").GetArrayLength());

        using var contentExport = await client.PostAsJsonAsync(exportPath, ExportRequest(project, selected, true), cancellation);
        Assert.Equal(HttpStatusCode.OK, contentExport.StatusCode);
        Assert.Equal("attachment", contentExport.Content.Headers.ContentDisposition?.DispositionType);
        var contentText = await contentExport.Content.ReadAsStringAsync(cancellation);
        Assert.DoesNotContain("private-canary", contentText, StringComparison.Ordinal);
        Assert.DoesNotContain(TestHost.OwnerToken, contentText, StringComparison.Ordinal);
        using var contentDocument = JsonDocument.Parse(contentText);
        var key = new WindowsObservatoryKeyStore(host.DataDirectory).Open();
        try
        {
            var clear = ObservatoryCaptureCipher.Decrypt(selected.Identity(), selected.Envelope(), key);
            try
            {
                using var expected = JsonDocument.Parse(clear);
                Assert.True(JsonElement.DeepEquals(expected.RootElement, contentDocument.RootElement.GetProperty("content")));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(clear);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        await using var db = await contexts.CreateDbContextAsync(cancellation);
        var audit = await db.ActivityEvents.AsNoTracking().Where(row => row.ProjectId == project &&
            row.Kind == "ObservatoryProtectedExportAdmitted").ToListAsync(cancellation);
        Assert.Equal(2, audit.Count);
        Assert.All(audit, row =>
        {
            using var payload = JsonDocument.Parse(row.PayloadJson);
            Assert.Equal(4, payload.RootElement.EnumerateObject().Count());
            Assert.Equal(1, payload.RootElement.GetProperty("revision").GetInt64());
            Assert.DoesNotContain("private-canary", row.PayloadJson, StringComparison.Ordinal);
        });
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER fixture_export_audit_failure BEFORE INSERT ON activity_events
            WHEN NEW.kind = 'ObservatoryProtectedExportAdmitted'
            BEGIN SELECT RAISE(ABORT, 'fixture audit unavailable'); END;
            """, cancellation);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(exportPath, ExportRequest(project, selected, true), cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(exportPath, ExportRequest(project, selected, false), cancellation)).StatusCode);
        Assert.Equal(2, await db.ActivityEvents.CountAsync(row => row.ProjectId == project &&
            row.Kind == "ObservatoryProtectedExportAdmitted", cancellation));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fixture_export_audit_failure;", cancellation);
    }

    private sealed class ReadbackClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
