using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Host.Composition;
using CodingAssistant.Host.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class ProjectEndpointTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Create_is_idempotent_per_request_id_and_conflicts_on_changed_content()
    {
        var client = host.CreateAuthenticatedClient();
        var body = new { requestId = HexId.New(), title = "Notes", objective = "Build notes" };

        var first = await client.PostAsJsonAsync("/api/projects", body, Token);
        var retry = await client.PostAsJsonAsync("/api/projects", body, Token);
        var changed = await client.PostAsJsonAsync("/api/projects", body with { objective = "Different" }, Token);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(await IdOf(first), await IdOf(retry));
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.Equal("IDEMPOTENCY_CONFLICT", await ErrorOf(changed));
    }

    [Fact]
    public async Task Created_project_can_be_read_listed_and_deleted()
    {
        var client = host.CreateAuthenticatedClient();
        var project = await host.SeedProjectAsync("Listed");

        var read = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project.Id}", Token);
        var list = await client.GetFromJsonAsync<JsonElement>("/api/projects?limit=100", Token);
        var deleted = await client.DeleteAsync($"/api/projects/{project.Id}", Token);
        var after = await client.GetAsync($"/api/projects/{project.Id}", Token);

        Assert.Equal("Listed", read.GetProperty("title").GetString());
        Assert.Contains(list.EnumerateArray(), p => p.GetProperty("id").GetString() == project.Id.Value);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
    }

    [Fact]
    public async Task Delete_is_refused_while_a_job_runs_and_allowed_after()
    {
        var project = await host.SeedProjectAsync();
        var jobs = host.Services.GetRequiredService<IJobQueue>();
        var id = await jobs.EnqueueAsync(BlockingJobHandler.Kind, project.Id, new { }, null, Token);
        await host.Blocking.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);

        var busy = await host.CreateAuthenticatedClient().DeleteAsync($"/api/projects/{project.Id}", Token);
        host.Blocking.Release();
        await jobs.WaitAsync(id, Token).WaitAsync(TimeSpan.FromSeconds(10), Token);
        var deleted = await host.CreateAuthenticatedClient().DeleteAsync($"/api/projects/{project.Id}", Token);

        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Equal("BUSY", await ErrorOf(busy));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Theory]
    [InlineData("""{"requestId":"0123456789abcdef0123456789abcdef","title":"","objective":"x"}""", "INVALID_INPUT")]
    [InlineData("""{"requestId":"short","title":"t","objective":"x"}""", "INVALID_ID")]
    public async Task Invalid_create_requests_are_rejected(string json, string code)
    {
        var response = await host.CreateAuthenticatedClient().PostAsync("/api/projects",
            new StringContent(json, System.Text.Encoding.UTF8, "application/json"), Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, await ErrorOf(response));
    }

    internal static async Task<string?> IdOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();

    internal static async Task<string?> ErrorOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString();
}

public sealed class InferenceEndpointTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Installed_models_and_capacity_are_reported()
    {
        var client = host.CreateAuthenticatedClient();

        var models = await client.GetFromJsonAsync<JsonElement>("/api/models", Token);
        var capacity = await client.GetFromJsonAsync<JsonElement>("/api/inference/capacity", Token);

        Assert.Equal(TestHost.InstalledModels, models.GetProperty("models").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(1, capacity.GetProperty("capacity").GetInt32());
    }

    [Fact]
    public async Task Role_models_default_then_follow_the_owner_choice()
    {
        var project = await host.SeedProjectAsync();
        var client = host.CreateAuthenticatedClient();
        var url = $"/api/projects/{project.Id}/agent-models";

        var defaults = await client.GetFromJsonAsync<JsonElement>(url, Token);
        var chosen = await client.PutAsJsonAsync(url + "/QaEngineer", new { model = "small:3b" }, Token);
        var missing = await client.PutAsJsonAsync(url + "/QaEngineer", new { model = "absent:7b" }, Token);
        var owner = await client.PutAsJsonAsync(url + "/ProductOwner", new { model = "small:3b" }, Token);

        Assert.Equal(6, defaults.GetProperty("agents").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
        Assert.True((await chosen.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("overridden").GetBoolean());
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "MODEL_NOT_INSTALLED"),
            (missing.StatusCode, await ProjectEndpointTests.ErrorOf(missing)));
        Assert.Equal((HttpStatusCode.BadRequest, "INVALID_AGENT_ROLE"),
            (owner.StatusCode, await ProjectEndpointTests.ErrorOf(owner)));
    }

    [Fact]
    public async Task A_model_request_appears_as_a_lease_and_as_engineering_activity()
    {
        var project = await host.SeedProjectAsync();
        var gate = host.Services.GetRequiredService<InferenceGate>();
        await using (var session = await gate.BeginAsync(
            new InferenceRequest(project.Id, AgentRole.TechnicalLead, "job-7", null, "qwen2.5-coder:14b"), Token))
        {
            await session.CompleteAsync();
        }

        var client = host.CreateAuthenticatedClient();
        var leases = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project.Id}/inference-leases", Token);
        var activity = await client.GetFromJsonAsync<JsonElement>(
            $"/api/projects/{project.Id}/activity?category=Engineering", Token);

        var lease = Assert.Single(leases.GetProperty("leases").EnumerateArray());
        Assert.Equal(("ResponseAccepted", "TechnicalLead", "job-7"),
            (lease.GetProperty("state").GetString(), lease.GetProperty("role").GetString(),
                lease.GetProperty("referenceId").GetString()));
        var events = activity.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal(["OllamaRequestStarted", "OllamaResponseAccepted"], events.Select(e => e.GetProperty("kind").GetString()));
        Assert.Equal("Local Ollama request started", events[0].GetProperty("label").GetString());
        Assert.Equal("TechnicalLead", events[0].GetProperty("actor").GetString());
    }

    [Fact]
    public async Task Unknown_activity_category_is_rejected()
    {
        var project = await host.SeedProjectAsync();

        var response = await host.CreateAuthenticatedClient()
            .GetAsync($"/api/projects/{project.Id}/activity?category=Gossip", Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}

public sealed class HttpActivityTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Feed_records_route_templates_but_never_request_values()
    {
        var project = await host.SeedProjectAsync();
        var client = host.CreateAuthenticatedClient();
        await client.GetAsync($"/api/projects/{project.Id}?probe=secret-value", Token);
        await host.CreateClient().GetAsync("/api/status", Token); // Unauthenticated: never recorded.
        await client.GetAsync("/api/http-activity", Token);

        var page = await client.GetFromJsonAsync<JsonElement>("/api/http-activity?limit=40", Token);
        var raw = page.GetRawText();
        var routes = page.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("route").GetString()).ToList();

        Assert.Contains("/api/projects/{projectId}", routes);
        Assert.DoesNotContain(project.Id.Value, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-value", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("/api/http-activity", routes);
        Assert.All(page.GetProperty("events").EnumerateArray(), e => Assert.NotEqual(401, e.GetProperty("statusCode").GetInt32()));
    }
}

public sealed class WindowsOwnerTokenTests
{
    [Fact]
    public void Empty_token_on_Windows_resolves_to_a_stable_protected_token()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("DPAPI is Windows-only; verified on the owner host.");
            return;
        }

        var directory = Path.Combine(Path.GetTempPath(), "ca-v2-dpapi-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = new CodingAssistantOptions { DataDirectory = directory }.ResolveOwnerToken().OwnerToken;
            var second = new CodingAssistantOptions { DataDirectory = directory }.ResolveOwnerToken().OwnerToken;

            Assert.Matches("^[0-9a-f]{64}$", first);
            Assert.Equal(first, second);
            Assert.DoesNotContain(first, File.ReadAllText(Path.Combine(directory, "owner-token.dpapi")), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Configured_token_is_never_replaced()
    {
        var options = new CodingAssistantOptions { OwnerToken = TestHost.OwnerToken, DataDirectory = "unused" };

        Assert.Equal(TestHost.OwnerToken, options.ResolveOwnerToken().OwnerToken);
    }
}
