using System.Net;
using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Host.Security;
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
            .WaitAsync(TimeSpan.FromSeconds(15), Token);

        Assert.Equal(JobState.Failed, failed.State);
        Assert.Contains(host.Logs.Entries, entry => entry.Contains("Job handler test.echo failed", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Entries, entry =>
            entry.Contains(TestHost.OwnerToken, StringComparison.Ordinal) ||
            entry.Contains(session, StringComparison.Ordinal) ||
            entry.Contains(wrong, StringComparison.Ordinal));
    }
}
