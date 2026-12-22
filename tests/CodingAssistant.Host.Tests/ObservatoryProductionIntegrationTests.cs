using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Host.Activity;
using CodingAssistant.Host.Configuration;
using CodingAssistant.Infrastructure;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

// Exercise the production one-second capture budget without contention from unrelated
// integration fixtures. This is the consent/lifecycle control, not a stress benchmark.
[Collection("Protected capture lifecycle")]
public sealed class ObservatoryProductionIntegrationTests
{
    [Fact]
    public void Protected_availability_requires_the_workspace_and_supported_platform()
    {
        var options = new CodingAssistantOptions { OwnerToken = TestHost.OwnerToken, ObservatoryProtectedCaptureEnabled = true };
        Assert.NotEmpty(options.Validate());
        options.ObservatoryEnabled = true;
        if (OperatingSystem.IsWindows())
        {
            Assert.Empty(options.Validate());
        }
        else
        {
            Assert.NotEmpty(options.Validate());
        }
    }

    [Theory]
    [InlineData(RecordingLevel.Operational, 0)]
    [InlineData(RecordingLevel.Detailed, 14)]
    [InlineData(RecordingLevel.FullProtocol, 22)]
    public async Task Production_composition_enforces_explicit_consent_and_real_capture_lifecycle(RecordingLevel level, int expected)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows-only protected capture integration.");
            return;
        }

        var token = TestContext.Current.CancellationToken;
        Func<int, CancellationToken, Task>? probeAdmission = null;
        var captureTimings = new ProtectedCaptureTestDiagnostics();
        using var host = new TestHost
        {
            ObservatoryEnabled = true,
            ProtectedCaptureEnabled = true,
            QualificationNormalLogging = true,
            QualificationServices = captureTimings.Install,
            QualificationChatFactory = (setup, logs) =>
                new ObservatoryOverheadAcceptanceTests.FixtureChat(setup, logs,
                    (round, cancellation) => probeAdmission?.Invoke(round, cancellation) ?? Task.CompletedTask,
                    secret: TestHost.OwnerToken),
        };
        host.Chat.PlanReply = ScriptedChat.TwoTaskPlan;
        var (client, url, version, sha) = await ApprovedAsync(host);
        using var authenticated = client;
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var plan = await PlanAsync(client, url, version, sha);
        var project = ProjectId.Parse(url.Split('/')[^1]);
        var other = (await host.SeedProjectAsync("No consent")).Id;
        var services = host.Services;
        Assert.NotNull(services.GetRequiredService<IProtectedRoundCapture>());
        Assert.NotNull(services.GetRequiredService<IRecordingPolicyControl>());
        Assert.NotNull(services.GetRequiredService<IObservatoryDiagnosticAccess>());
        Assert.Single(services.GetServices<IHostedService>(), worker => worker is ObservatoryCleanupWorker);
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var keyPath = Path.Combine(host.DataDirectory, WindowsObservatoryKeyStore.FileName);
        var receiptPath = Path.Combine(host.DataDirectory, WindowsObservatoryKeyStore.ReceiptName);
        using var control = host.CreateAuthenticatedClient();
        control.BaseAddress = new Uri("http://127.0.0.1:12345");
        control.DefaultRequestHeaders.Add("Origin", "http://127.0.0.1:12345");
        control.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
        control.DefaultRequestHeaders.Add("X-CodingAssistant-Client", "observatory-recording");
        var path = url + "/observatory/recording";
        var initial = await control.GetFromJsonAsync<JsonElement>(path, token);
        Assert.Equal("Operational", initial.GetProperty("level").GetString());
        Assert.False(initial.GetProperty("protectedKeyReady").GetBoolean());
        Assert.False(File.Exists(keyPath));
        Assert.False(File.Exists(receiptPath));
        using var refused = await control.PutAsJsonAsync(path, Change(0, RecordingLevel.Detailed), token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.False(File.Exists(keyPath));
        Assert.False(File.Exists(receiptPath));
        await using var db = await contexts.CreateDbContextAsync(token);
        Assert.Empty(await db.ObservatoryPolicies.ToListAsync(token));

        // Explicit maintenance implementation on disposable data; never run against owner data.
        await InfrastructureServices.InitializeObservatoryKeyAsync(host.DataDirectory, token);
        Assert.True(File.Exists(keyPath));
        Assert.True(File.Exists(receiptPath));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InfrastructureServices.InitializeObservatoryKeyAsync(host.DataDirectory, token));
        Assert.Empty(await db.ObservatoryPolicies.ToListAsync(token));
        var ready = await control.GetFromJsonAsync<JsonElement>(path, token);
        Assert.True(ready.GetProperty("protectedKeyReady").GetBoolean());
        Assert.False(ready.GetProperty("protectedCaptureAvailable").GetBoolean());

        if (level != RecordingLevel.Operational)
        {
            using var consent = await control.PutAsJsonAsync(path, Change(0, level), token);
            Assert.Equal(HttpStatusCode.OK, consent.StatusCode);
            var consentStatus = await consent.Content.ReadFromJsonAsync<JsonElement>(token);
            Assert.Equal("CurrentConsent", consentStatus.GetProperty("reason").GetString());
            Assert.True(consentStatus.GetProperty("protectedCaptureAvailable").GetBoolean());
        }

        // Probe the same production admission port during a real active transport lease.
        // These extra test-only reads are not part of the performance workload.
        AgentCall? admittedCall = null;
        string? admittedLease = null;
        probeAdmission = async (round, cancellation) =>
        {
            if (round != 1)
            {
                return;
            }

            await using var probe = await contexts.CreateDbContextAsync(cancellation);
            var lease = await probe.InferenceLeases.AsNoTracking().SingleAsync(row =>
                row.ProjectId == project && row.Role == AgentRole.SoftwareEngineer &&
                row.State == InferenceLeaseState.Active, cancellation);
            var activeRun = await probe.EngineeringRuns.AsNoTracking().SingleAsync(row => row.ProjectId == project, cancellation);
            var activeJob = activeRun.JobId ?? throw new InvalidOperationException("Missing engineering job.");
            var tasks = await probe.EngineeringRunTasks.AsNoTracking().Where(row => row.RunId == activeRun.Id)
                .ToListAsync(cancellation);
            var workItem = tasks.Single(row => EngineeringRunState.ReferenceFor(activeRun.Id, row.WorkItemId) == lease.ReferenceId);
            var binding = new AgentWorkBinding(activeRun.Id, workItem.WorkItemId, activeJob.Value);
            var call = new AgentCall(project, AgentRole.SoftwareEngineer, AgentPurpose.SoftwareEngineer,
                lease.Model, lease.ReferenceId, lease.SourceSha256, "", [])
            {
                Trace = new AgentTraceContext(HexId.New(), 1, 1),
                WorkBinding = binding,
            };
            var capture = services.GetRequiredService<IProtectedRoundCapture>();
            var admitted = await capture.BeginAsync(call, lease.Id, cancellation);
            if (level == RecordingLevel.Operational)
            {
                Assert.Null(admitted);
            }
            else
            {
                Assert.NotNull(admitted);
                Assert.Equal(level, admitted.Level);
                Assert.Equal(1, admitted.Revision);
            }

            Assert.Null(await capture.BeginAsync(call with { ProjectId = other }, lease.Id, cancellation));
            Assert.Null(await capture.BeginAsync(call, HexId.New(), cancellation));
            Assert.Null(await capture.BeginAsync(call with { Model = "different:7b" }, lease.Id, cancellation));
            Assert.Null(await capture.BeginAsync(call with { SourceSha256 = Sha256Hex.Of("different source").Value },
                lease.Id, cancellation));
            Assert.Null(await capture.BeginAsync(call with { WorkBinding = binding with { JobId = HexId.New() } },
                lease.Id, cancellation));
            Assert.Null(await capture.BeginAsync(call with { ReferenceId = "unrelated" }, lease.Id, cancellation));
            Assert.Null(await capture.BeginAsync(call with { Trace = null }, lease.Id, cancellation));
            admittedCall = call;
            admittedLease = lease.Id;
        };

        using var started = await client.PostAsJsonAsync(url + "/engineering-runs", new
        {
            planRevision = 1,
            planSha256 = plan.GetProperty("planSha256").GetString(),
        }, token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var runId = (await started.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("run").GetProperty("id").GetString()!;
        var run = await db.EngineeringRuns.AsNoTracking().SingleAsync(row => row.Id == runId, token);
        var job = run.JobId ?? throw new InvalidOperationException("Missing engineering job.");
        await services.GetRequiredService<IJobQueue>().WaitAsync(job, token).WaitAsync(TestLimits.Stuck, token);
        var completed = await client.GetFromJsonAsync<JsonElement>(url + "/engineering-runs/" + runId, token);
        Assert.Equal("Generated", completed.GetProperty("run").GetProperty("state").GetString());
        Assert.NotNull(admittedCall);
        Assert.NotNull(admittedLease);
        Assert.Null(await services.GetRequiredService<IProtectedRoundCapture>().BeginAsync(admittedCall, admittedLease, token));
        Assert.Equal(2, await db.EngineeringSourceWrites.CountAsync(row => row.RunId == runId, token));
        Assert.Equal(23, await db.ActivityEvents.CountAsync(row => row.ProjectId == project &&
            row.Kind == "ObservatoryInvocationObserved", token));
        var captures = await db.ObservatoryCaptures.AsNoTracking().ToListAsync(token);
        Assert.True(captures.Count == expected,
            $"Expected {expected} protected captures, actual {captures.Count}. " +
            captureTimings.Describe(captures.Select(row =>
                $"{row.InvocationId}/{row.Round}/{row.Classification}/{row.ConsultationOrdinal}")));
        Assert.Equal(expected, await db.ObservatoryCaptureMetadata.CountAsync(token));
        Assert.All(captures, row => Assert.Equal(project, row.ProjectId));
        var otherStatus = await control.GetFromJsonAsync<JsonElement>($"/api/projects/{other.Value}/observatory/recording", token);
        Assert.False(otherStatus.GetProperty("protectedCaptureAvailable").GetBoolean());
        Assert.Equal(0, otherStatus.GetProperty("revision").GetInt64());
        if (expected == 0)
        {
            File.Delete(keyPath);
            Assert.True(File.Exists(receiptPath));
            Assert.False(services.GetRequiredService<IObservatoryKeyStatus>().IsAvailable());
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                InfrastructureServices.InitializeObservatoryKeyAsync(host.DataDirectory, token));
            Assert.False(File.Exists(keyPath));
            return;
        }

        foreach (var row in captures)
        {
            var capturePath = url + "/observatory/invocations/" + row.InvocationId + "/captures/" + row.Id + "?revision=1";
            using var response = await control.GetAsync(capturePath, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var json = await response.Content.ReadAsStringAsync(token);
            Assert.DoesNotContain(TestHost.OwnerToken, json, StringComparison.Ordinal);
        }

        var selected = captures.First(row => row.Classification == CaptureClassification.Response);
        var root = url + "/observatory/invocations/" + selected.InvocationId;
        var detail = root + "/captures/" + selected.Id + "?revision=1";
        using var exported = await control.PostAsJsonAsync(root + "/exports", new
        {
            revision = 1,
            mode = "Content",
            captureId = selected.Id,
            confirmation = $"EXPORT {project.Value} {selected.InvocationId} 1 CONTENT {selected.Id}",
        }, token);
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        Assert.DoesNotContain(TestHost.OwnerToken, await exported.Content.ReadAsStringAsync(token), StringComparison.Ordinal);

        // Losing the receipt must deny protected content even with a present DPAPI key.
        File.Delete(receiptPath);
        var unavailable = await control.GetFromJsonAsync<JsonElement>(path, token);
        Assert.False(unavailable.GetProperty("protectedKeyReady").GetBoolean());
        Assert.False(unavailable.GetProperty("protectedCaptureAvailable").GetBoolean());
        Assert.Equal("KeyUnavailable", unavailable.GetProperty("reason").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await control.GetAsync(detail, token)).StatusCode);
        File.Delete(keyPath);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await control.PutAsJsonAsync(path, Change(1, level), token)).StatusCode);
        Assert.False(File.Exists(keyPath));
        Assert.False(File.Exists(receiptPath));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InfrastructureServices.InitializeObservatoryKeyAsync(host.DataDirectory, token));
        using var revoked = await control.PutAsJsonAsync(path, Change(1, RecordingLevel.Operational), token);
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await control.GetAsync(detail, token)).StatusCode);
        using var purge = await control.PostAsJsonAsync(path + "/purge", new
        {
            expectedRevision = 2,
            confirmation = $"PURGE {project.Value} 2",
        }, token);
        Assert.Equal(HttpStatusCode.OK, purge.StatusCode);
        Assert.Empty(await db.ObservatoryCaptures.ToListAsync(token));
        Assert.Empty(await db.ObservatoryCaptureMetadata.ToListAsync(token));
        Assert.Equal(2, await db.EngineeringSourceWrites.CountAsync(row => row.RunId == runId, token));
        Assert.False(File.Exists(keyPath));

        object Change(long revision, RecordingLevel next) => new
        {
            level = next.ToString(),
            expectedRevision = revision,
            confirmation = $"RECORD {project.Value} {revision} {next}",
        };
    }
}

[CollectionDefinition("Protected capture lifecycle", DisableParallelization = true)]
public sealed class ProtectedCaptureLifecycleCollection
{
}
