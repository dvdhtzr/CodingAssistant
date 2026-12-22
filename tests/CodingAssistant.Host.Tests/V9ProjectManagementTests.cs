using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class V9ProjectManagementTests
{
    [Fact]
    public async Task Exact_project_crud_is_idempotent_scoped_and_rejects_busy_deletion()
    {
        using var host = new TestHost();
        using var client = host.CreateAuthenticatedClient();
        var cancellation = TestContext.Current.CancellationToken;
        var request = new { requestId = HexId.New(), title = "V9 fixture A", objective = "Saved objective A" };
        using var first = await client.PostAsJsonAsync("/api/projects", request, cancellation);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var a = (await first.Content.ReadFromJsonAsync<JsonElement>(cancellation)).GetProperty("id").GetString();
        using var repeat = await client.PostAsJsonAsync("/api/projects", request, cancellation);
        Assert.Equal(HttpStatusCode.Created, repeat.StatusCode);
        Assert.Equal(a, (await repeat.Content.ReadFromJsonAsync<JsonElement>(cancellation)).GetProperty("id").GetString());
        using var conflict = await client.PostAsJsonAsync("/api/projects",
            new { request.requestId, request.title, objective = "Different objective" }, cancellation);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var b = await host.SeedProjectAsync("V9 fixture B", "Saved objective B");
        var list = await client.GetFromJsonAsync<JsonElement>("/api/projects?limit=100", cancellation);
        Assert.Equal(2, list.GetArrayLength());
        var exact = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{a}", cancellation);
        Assert.Equal("Saved objective A", exact.GetProperty("objective").GetString());
        using var unauthenticated = host.CreateClient();
        using var denied = await unauthenticated.DeleteAsync($"/api/projects/{a}", cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        var jobs = host.Services.GetRequiredService<IJobQueue>();
        var id = await jobs.EnqueueAsync(BlockingJobHandler.Kind, new ProjectId(a!), new EchoPayload(false), null, cancellation);
        await host.Blocking.Started.Task.WaitAsync(TestLimits.Stuck, cancellation);
        try
        {
            using var busy = await client.DeleteAsync($"/api/projects/{a}", cancellation);
            Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        }
        finally
        {
            host.Blocking.Release();
        }
        await jobs.WaitAsync(id, cancellation).WaitAsync(TestLimits.Stuck, cancellation);

        using var deleted = await client.DeleteAsync($"/api/projects/{a}", cancellation);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var missing = await client.GetAsync($"/api/projects/{a}", cancellation);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var remaining = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{b.Id}", cancellation);
        Assert.Equal("Saved objective B", remaining.GetProperty("objective").GetString());
    }
}
