using System.Net;
using System.Text.Json;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Host.Security;
using CodingAssistant.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class OpenApiTests(TestHost host) : IClassFixture<TestHost>
{
    [Fact]
    public async Task OpenApi_document_describes_the_api_and_requires_authentication()
    {
        var anonymous = await host.CreateClient()
            .GetAsync("/api/openapi/v1.json", TestContext.Current.CancellationToken);
        var document = await host.CreateAuthenticatedClient()
            .GetStringAsync("/api/openapi/v1.json", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        var paths = JsonDocument.Parse(document).RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/status", out _));
        Assert.True(paths.TryGetProperty("/api/projects/{projectId}/activity", out _));
    }
}

/// <summary>Checks the logging policy in docs/LOGGING.md: credentials never reach any log.</summary>
public sealed class LoggingPolicyTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Tokens_never_appear_in_logs_even_on_failures()
    {
        var session = new BrowserSessions(Convert.FromHexString(TestHost.OwnerToken), TimeProvider.System).Issue();
        var wrong = new string('e', 64);

        await host.CreateAuthenticatedClient().GetAsync("/api/status", Token);
        await host.CreateAuthenticatedClient(session).GetAsync("/api/status", Token);
        await host.CreateAuthenticatedClient(wrong).GetAsync("/api/status", Token);
        await host.CreateAuthenticatedClient().GetAsync("/api/projects/not-an-id/activity", Token);
        var project = await host.SeedProjectAsync();
        var jobs = host.Services.GetRequiredService<IJobQueue>();
        var failed = await jobs.WaitAsync(
            await jobs.EnqueueAsync(EchoJobHandler.Kind, project.Id, new EchoPayload(true), null, Token), Token)
            .WaitAsync(TestLimits.Stuck, Token);

        Assert.Equal(JobState.Failed, failed.State);
        Assert.Contains(host.Logs.Entries, entry => entry.Contains("Job handler test.echo failed", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Entries, entry =>
            entry.Contains(TestHost.OwnerToken, StringComparison.Ordinal) ||
            entry.Contains(session, StringComparison.Ordinal) ||
            entry.Contains(wrong, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_refused_request_or_job_logs_the_types_of_its_cause_but_not_their_messages()
    {
        const string canary = "http://private-address.invalid/";
        using var local = TestHost.Open(qualificationServices: services =>
        {
            services.AddSingleton<IModelCatalog>(new UnreachableCatalog(canary));
            services.AddSingleton<IJobHandler>(new UnreachableHandler(canary));
        });
        using var client = local.CreateAuthenticatedClient();

        using var response = await client.GetAsync("/api/models", Token);
        await ApiErrors.Refused(response, HttpStatusCode.ServiceUnavailable, "LOCAL_MODEL_UNAVAILABLE");
        var project = await local.SeedProjectAsync();
        var jobs = local.Services.GetRequiredService<IJobQueue>();
        var failed = await jobs.WaitAsync(await jobs.EnqueueAsync(UnreachableHandler.Kind, project.Id, new EchoPayload(false),
            null, Token), Token).WaitAsync(TestLimits.Stuck, Token);

        Assert.Equal("LOCAL_MODEL_UNAVAILABLE", failed.ErrorCode);
        Assert.Contains(local.Logs.Entries, entry => entry.Contains("LOCAL_MODEL_UNAVAILABLE in ", StringComparison.Ordinal) &&
            entry.Contains("caused by HttpRequestException < IOException", StringComparison.Ordinal));
        Assert.Contains(local.Logs.Entries, entry => entry.Contains("Job handler test.unreachable stopped", StringComparison.Ordinal) &&
            entry.Contains("caused by HttpRequestException < IOException", StringComparison.Ordinal));
        Assert.DoesNotContain(local.Logs.Entries, entry => entry.Contains(canary, StringComparison.Ordinal));
    }

    private static DomainException Unreachable(string canary) =>
        new(ErrorCode.LocalModelUnavailable, new HttpRequestException(canary, new IOException(canary)));

    private sealed class UnreachableCatalog(string canary) : IModelCatalog
    {
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellation) => throw Unreachable(canary);

        public Task<string?> DigestAsync(string model, CancellationToken cancellation) => throw Unreachable(canary);
    }

    private sealed class UnreachableHandler(string canary) : IJobHandler
    {
        public const string Kind = "test.unreachable";

        string IJobHandler.Kind => Kind;

        public Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation) => throw Unreachable(canary);
    }
}
