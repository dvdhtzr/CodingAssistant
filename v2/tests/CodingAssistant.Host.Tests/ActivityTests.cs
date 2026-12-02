using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Host.Activity;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class ActivityTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Job_activity_is_readable_in_order_through_the_api()
    {
        var project = await host.SeedProjectAsync();
        var jobs = host.Services.GetRequiredService<IJobQueue>();

        var id = await jobs.EnqueueAsync(EchoJobHandler.Kind, project.Id, new EchoPayload(false), null, Token);
        var finished = await jobs.WaitAsync(id, Token).WaitAsync(Timeout, Token);
        var page = await host.CreateAuthenticatedClient()
            .GetFromJsonAsync<JsonElement>($"/api/projects/{project.Id}/activity", Token);

        Assert.Equal(JobState.Succeeded, finished.State);
        var kinds = page.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("kind").GetString());
        Assert.Equal(["job.queued", "job.running", "job.succeeded"], kinds);
        var jobId = page.GetProperty("events")[0].GetProperty("payload").GetProperty("jobId").GetString();
        Assert.Equal(id.Value, jobId);
    }

    [Fact]
    public async Task Activity_cursor_returns_only_newer_events()
    {
        var project = await host.SeedProjectAsync();
        var jobs = host.Services.GetRequiredService<IJobQueue>();
        await jobs.WaitAsync(await jobs.EnqueueAsync(EchoJobHandler.Kind, project.Id, new EchoPayload(false), null, Token), Token)
            .WaitAsync(Timeout, Token);
        var client = host.CreateAuthenticatedClient();

        var first = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project.Id}/activity?limit=1", Token);
        var after = first.GetProperty("nextAfter").GetInt64();
        var rest = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project.Id}/activity?after={after}", Token);

        Assert.Single(first.GetProperty("events").EnumerateArray());
        Assert.Equal(2, rest.GetProperty("events").GetArrayLength());
        Assert.All(rest.GetProperty("events").EnumerateArray(), e => Assert.True(e.GetProperty("sequence").GetInt64() > after));
    }

    [Fact]
    public async Task Invalid_project_id_maps_to_a_400_error_code()
    {
        var response = await host.CreateAuthenticatedClient().GetAsync("/api/projects/not-an-id/activity", Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_ID", (await response.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Hub_sends_a_hint_to_watchers_of_the_project()
    {
        var project = await host.SeedProjectAsync();
        var hinted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var connection = Connect(TestHost.OwnerToken);
        connection.On<string>(ActivityHub.ActivityAvailable, id => hinted.TrySetResult(id));
        await connection.StartAsync(Token);
        await connection.InvokeAsync("Watch", project.Id.Value, Token);

        var jobs = host.Services.GetRequiredService<IJobQueue>();
        await jobs.EnqueueAsync(EchoJobHandler.Kind, project.Id, new EchoPayload(false), null, Token);

        Assert.Equal(project.Id.Value, await hinted.Task.WaitAsync(Timeout, Token));
    }

    [Fact]
    public async Task Hub_refuses_unauthenticated_connections()
    {
        await using var connection = Connect("f".PadRight(64, 'f'));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync(Token));
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }

    [Fact]
    public async Task Hub_offers_only_long_polling_so_tokens_stay_out_of_urls()
    {
        var response = await host.CreateAuthenticatedClient()
            .PostAsync(ActivityHub.Path + "/negotiate?negotiateVersion=1", null, Token);
        var negotiation = await response.Content.ReadFromJsonAsync<JsonElement>(Token);

        var transports = negotiation.GetProperty("availableTransports").EnumerateArray()
            .Select(t => t.GetProperty("transport").GetString());
        Assert.Equal(["LongPolling"], transports);
    }

    private HubConnection Connect(string token) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(host.Server.BaseAddress, ActivityHub.Path), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => host.Server.CreateHandler();
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
}
