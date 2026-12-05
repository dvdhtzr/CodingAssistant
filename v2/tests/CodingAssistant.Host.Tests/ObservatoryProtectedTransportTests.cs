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
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

public sealed class ObservatoryProtectedTransportTests
{
    [Theory]
    [InlineData(RecordingLevel.Operational, "Normal")]
    [InlineData(RecordingLevel.Detailed, "Normal")]
    [InlineData(RecordingLevel.FullProtocol, "Normal")]
    [InlineData(RecordingLevel.FullProtocol, "MissingKey")]
    [InlineData(RecordingLevel.FullProtocol, "Revoke")]
    [InlineData(RecordingLevel.Operational, "LateConsent")]
    public async Task Protected_transport_fixture_retains_only_sanitized_exact_rounds(RecordingLevel level, string scenario)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows DPAPI protected transport fixture.");
            return;
        }

        var token = TestContext.Current.CancellationToken;
        Func<int, CancellationToken, Task>? changeConsent = null;
        using var host = new TestHost
        {
            ObservatoryEnabled = true,
            QualificationChatFactory = (setup, logs) => new ObservatoryOverheadAcceptanceTests.FixtureChat(setup, logs,
                (round, cancellation) => changeConsent?.Invoke(round, cancellation) ?? Task.CompletedTask),
            QualificationServices = services => services.AddSingleton<IProtectedRoundCapture>(provider =>
            {
                var contexts = provider.GetRequiredService<IDbContextFactory<AppDbContext>>();
                var clock = provider.GetRequiredService<TimeProvider>();
                var store = new EfObservatoryCaptureStore(contexts, clock);
                var association = new CaptureAssociation(provider.GetRequiredService<IObservatoryHistoryReader>());
                var keys = new WindowsObservatoryKeyStore(provider.GetRequiredService<SqliteDatabase>().Directory);
                return new EfProtectedRoundCapture(contexts, store, association, keys, clock,
                    () => [TestHost.OwnerToken, "private-canary"]);
            }),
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

        if (scenario == "Revoke")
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
        if (level == RecordingLevel.Operational || scenario != "Normal")
        {
            Assert.Empty(rows);
            Assert.Equal(scenario is "Revoke" or "LateConsent",
                File.Exists(Path.Combine(host.DataDirectory, WindowsObservatoryKeyStore.FileName)));
            return;
        }

        Assert.Equal(4, rows.Count(c => c.Classification == CaptureClassification.Response));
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

        // Even the qualification-only DI registration does not unlock any public API.
        var status = await client.GetFromJsonAsync<JsonElement>(url + "/observatory/recording", token);
        Assert.False(status.GetProperty("protectedCaptureAvailable").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url + "/observatory/captures/" + rows[0].Id, token)).StatusCode);
    }
}
