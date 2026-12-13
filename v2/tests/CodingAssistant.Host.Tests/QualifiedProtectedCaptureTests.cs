using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class QualifiedInitialEngineerTests
{
    [Theory]
    [InlineData(true, false, RecordingLevel.Detailed, "Normal", 14)]
    [InlineData(true, false, RecordingLevel.FullProtocol, "Normal", 22)]
    [InlineData(false, true, RecordingLevel.Detailed, "Normal", 14)]
    [InlineData(false, true, RecordingLevel.FullProtocol, "Normal", 22)]
    [InlineData(true, true, RecordingLevel.Detailed, "Normal", 14)]
    [InlineData(true, true, RecordingLevel.FullProtocol, "Normal", 22)]
    [InlineData(true, true, RecordingLevel.Operational, "Normal", 0)]
    [InlineData(true, true, RecordingLevel.FullProtocol, "MissingKey", 0)]
    [InlineData(true, true, RecordingLevel.FullProtocol, "StorageFailure", 0)]
    [InlineData(true, true, RecordingLevel.FullProtocol, "RevokeDuringRead", 5)]
    [InlineData(true, true, RecordingLevel.Operational, "LateConsent", 0)]
    public async Task Qualified_rounds_use_g1_consent_cipher_and_audited_projection_readback(bool streaming, bool native,
        RecordingLevel level, string scenario, int expectedCaptures)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows-only G1 protected capture composition.");
            return;
        }

        var tool = native ? NativeTool.Replace("private-canary", "notes", StringComparison.Ordinal)
            : Answer(LegacyTool.Replace("private-canary", "notes", StringComparison.Ordinal));
        if (streaming && native)
        {
            tool = tool.Replace("\"done\":true,\"done_reason\":\"stop\"", "\"done\":false", StringComparison.Ordinal) + "\n" + Answer("");
        }

        // Two genuine frames with a split known secret; private thinking is discarded by the adapter.
        // Nonstreaming retains the same complete unsafe answer for equivalent correction behavior.
        var unsafeAnswer = "Authorization: Bearer " + TestHost.OwnerToken;
        var rejected = streaming
            ? JsonSerializer.Serialize(new
            {
                done = false,
                message = new { role = "assistant", content = unsafeAnswer[..^32], thinking = "private-reasoning-canary" },
            }) + "\n" + Answer(unsafeAnswer[^32..])
            : Answer(unsafeAnswer);
        using var transport = new FixtureTransport(streaming, Answer(ScriptedChat.Implementation),
            tool, rejected, Answer(ScriptedChat.AppReply));
        var captureTimings = new ProtectedCaptureTestDiagnostics();
        using var host = FixtureHost(streaming, native, true, transport, protectedCapture: true,
            captureDiagnostics: captureTimings);
        host.Chat.PlanReply = ScriptedChat.TwoTaskPlan;
        var callbacks = 0;
        var midReadCaptureCount = -1;
        var (project, runId) = await RunAsync(host, async selected =>
        {
            var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            var store = host.Services.GetRequiredService<EfObservatoryCaptureStore>();
            await InfrastructureServices.InitializeObservatoryKeyAsync(host.DataDirectory, Token);
            if (level != RecordingLevel.Operational)
            {
                var initial = await store.ReadPolicyAsync(selected, Token);
                await store.ChangePolicyAsync(selected, initial.Revision, level, initial.ConfirmationFor(level), true, Token);
            }

            if (scenario == "MissingKey")
            {
                File.Delete(Path.Combine(host.DataDirectory, WindowsObservatoryKeyStore.FileName));
            }
            else if (scenario == "StorageFailure")
            {
                await using var fault = await contexts.CreateDbContextAsync(Token);
                await fault.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER qualified_fixture_capture_failure BEFORE INSERT ON observatory_capture_metadata
                    BEGIN SELECT RAISE(ABORT, 'fixture diagnostic failure'); END;
                    """, Token);
            }

            transport.DuringRead = async (round, cancellation) =>
            {
                callbacks++;
                if (round != 2)
                {
                    return;
                }

                await using var pending = await contexts.CreateDbContextAsync(cancellation);
                midReadCaptureCount = await pending.ObservatoryCaptures.CountAsync(row => row.ProjectId == selected, cancellation);
                if (scenario is "RevokeDuringRead" or "LateConsent")
                {
                    var current = await store.ReadPolicyAsync(selected, cancellation);
                    var next = scenario == "RevokeDuringRead" ? RecordingLevel.Operational : RecordingLevel.FullProtocol;
                    await store.ChangePolicyAsync(selected, current.Revision, next, current.ConfirmationFor(next),
                        next != RecordingLevel.Operational, cancellation);
                }
            };
        });

        Assert.Equal(4, callbacks);
        Assert.Equal(4, transport.Bodies.Count);
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync(Token);
        Assert.Equal(EngineeringRunStatus.Generated, (await db.EngineeringRuns.SingleAsync(r => r.Id == runId, Token)).Status);
        Assert.Equal(2, await db.EngineeringSourceWrites.CountAsync(w => w.RunId == runId, Token));
        Assert.Equal(2, await db.EngineeringSourceProvenance.CountAsync(w => w.RunId == runId, Token));
        var captures = await db.ObservatoryCaptures.AsNoTracking().Where(row => row.ProjectId == project).ToListAsync(Token);
        Assert.True(captures.Count == expectedCaptures,
            $"Expected {expectedCaptures} protected captures, actual {captures.Count}. " +
            captureTimings.Describe(captures.Select(row =>
                $"{row.InvocationId}/{row.Round}/{row.Classification}/{row.ConsultationOrdinal}")));
        Assert.Equal(expectedCaptures, await db.ObservatoryCaptureMetadata.CountAsync(Token));
        Assert.Equal(expectedCaptures == 0 ? 0 : level == RecordingLevel.FullProtocol ? 5 : 3, midReadCaptureCount);
        var events = await db.ActivityEvents.AsNoTracking().Where(row => row.ProjectId == project).ToListAsync(Token);
        Assert.All(events, row =>
        {
            Assert.DoesNotContain(TestHost.OwnerToken, row.PayloadJson, StringComparison.Ordinal);
            Assert.DoesNotContain("private-reasoning-canary", row.PayloadJson, StringComparison.Ordinal);
        });
        Assert.DoesNotContain(host.Logs.Entries, entry => entry.Contains("private-reasoning-canary", StringComparison.Ordinal) ||
            entry.Contains("Authorization: Bearer " + TestHost.OwnerToken, StringComparison.Ordinal));

        if (expectedCaptures == 0)
        {
            if (scenario == "MissingKey")
            {
                Assert.False(File.Exists(Path.Combine(host.DataDirectory, WindowsObservatoryKeyStore.FileName)));
            }

            return;
        }

        using var client = host.CreateAuthenticatedClient();
        client.BaseAddress = new Uri("http://127.0.0.1:12345");
        client.DefaultRequestHeaders.Add("Origin", "http://127.0.0.1:12345");
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
        client.DefaultRequestHeaders.Add("X-CodingAssistant-Client", "observatory-recording");
        var prefix = $"/api/projects/{project.Value}/observatory/invocations/";
        var sample = captures[0];
        string Detail(ObservatoryCaptureRow row) => prefix + row.InvocationId + "/captures/" + row.Id + "?revision=1";
        if (scenario == "RevokeDuringRead")
        {
            Assert.Single(captures.Select(row => row.InvocationId).Distinct());
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Detail(sample), Token)).StatusCode);
            return;
        }

        var other = (await host.SeedProjectAsync("Other protected project")).Id;
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Detail(sample).Replace(project.Value, other.Value,
            StringComparison.Ordinal), Token)).StatusCode);
        var safeAnswers = new List<string>();
        var usefulInstructions = false;
        var actualAtlas = false;
        var actualNativeCall = false;
        var actualNativeContinuation = false;
        var splitSecretOmitted = false;
        foreach (var row in captures)
        {
            using var response = await client.GetAsync(Detail(row), Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var json = await response.Content.ReadAsStringAsync(Token);
            Assert.DoesNotContain(TestHost.OwnerToken, json, StringComparison.Ordinal);
            Assert.DoesNotContain("private-reasoning-canary", json, StringComparison.Ordinal);
            Assert.DoesNotContain(TestHost.OwnerToken[..32], json, StringComparison.Ordinal);
            using var document = JsonDocument.Parse(json);
            var content = document.RootElement.GetProperty("content");
            if (row.Classification == CaptureClassification.Response && content.TryGetProperty("segments", out var segments))
            {
                safeAnswers.Add(segments[0].GetString()!);
            }
            else if (row.Classification == CaptureClassification.Instructions && content.TryGetProperty("messages", out var instructions))
            {
                usefulInstructions |= instructions.EnumerateArray().Any(m => m.GetProperty("content").ValueKind == JsonValueKind.String);
            }
            else if (row.Classification == CaptureClassification.AtlasResult && content.TryGetProperty("name", out var name))
            {
                actualAtlas |= name.GetString() == "atlas.find_symbols";
            }
            else if (row.Classification == CaptureClassification.ProviderResponse)
            {
                Assert.Equal("QualifiedCompletedRoundFields", content.GetProperty("projection").GetString());
                Assert.Equal(streaming, content.GetProperty("streaming").GetBoolean());
                if (content.TryGetProperty("nativeCall", out var call))
                {
                    actualNativeCall |= call.GetProperty("name").GetString() == "atlas_find_symbols" &&
                        call.GetProperty("argument").GetString() == "notes" && !content.TryGetProperty("assembledAnswer", out _);
                }

                if (content.TryGetProperty("assembledAnswer", out var answer) && answer.ValueKind == JsonValueKind.Null)
                {
                    splitSecretOmitted |= !streaming || content.GetProperty("frames").GetInt32() == 2;
                }
            }
            else if (row.Classification == CaptureClassification.ProviderRequest)
            {
                Assert.Equal("QualifiedRequestFields", content.GetProperty("projection").GetString());
                actualNativeContinuation |= content.GetProperty("messages").EnumerateArray().Any(m =>
                    m.GetProperty("role").GetString() == "tool" && m.GetProperty("tool_name").GetString() == "atlas_find_symbols");
            }
        }

        Assert.Contains(ScriptedChat.Implementation.Trim(), safeAnswers);
        Assert.Contains(ScriptedChat.AppReply.Trim(), safeAnswers);
        Assert.True(usefulInstructions);
        Assert.True(actualAtlas);
        if (level == RecordingLevel.FullProtocol)
        {
            Assert.Equal(native, actualNativeCall);
            Assert.Equal(native, actualNativeContinuation);
            Assert.True(splitSecretOmitted);
        }

        var selectedCapture = captures.First(row => row.Classification == (level == RecordingLevel.FullProtocol
            ? CaptureClassification.ProviderResponse : CaptureClassification.Response));
        using var exported = await client.PostAsJsonAsync(prefix + selectedCapture.InvocationId + "/exports", new
        {
            revision = 1,
            mode = "Content",
            captureId = selectedCapture.Id,
            confirmation = $"EXPORT {project.Value} {selectedCapture.InvocationId} 1 CONTENT {selectedCapture.Id}",
        }, Token);
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        Assert.DoesNotContain(TestHost.OwnerToken, await exported.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        var captureStore = host.Services.GetRequiredService<EfObservatoryCaptureStore>();
        var consent = await captureStore.ReadPolicyAsync(project, Token);
        await captureStore.ChangePolicyAsync(project, consent.Revision, RecordingLevel.Operational,
            consent.ConfirmationFor(RecordingLevel.Operational), false, Token);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Detail(selectedCapture), Token)).StatusCode);
    }
}
