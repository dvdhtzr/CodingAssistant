using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class V9ProjectManagementTests
{
    [Fact]
    public async Task React_framework_target_is_rejected_over_a_non_javascript_language_target()
    {
        using var host = new TestHost();
        using var client = host.CreateAuthenticatedClient();
        var cancellation = TestContext.Current.CancellationToken;
        var project = await host.SeedProjectAsync();
        var current = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project.Id}", cancellation);

        var response = await client.PutAsJsonAsync($"/api/projects/{project.Id}/framework-target", new
        {
            expectedRevision = current.GetProperty("revision").GetInt32(),
            target = new { framework = DocumentationFramework.React, frameworkVersion = "19.3.1" },
        }, cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("{\"error\":\"INVALID_INPUT\"}",
            await response.Content.ReadAsStringAsync(cancellation));
    }

    [Fact]
    public async Task React_framework_target_is_persisted_only_over_a_javascript_target()
    {
        using var host = new TestHost();
        using var client = host.CreateAuthenticatedClient();
        var cancellation = TestContext.Current.CancellationToken;
        var project = await host.SeedProjectAsync();
        var current = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project.Id}", cancellation);
        var revision = current.GetProperty("revision").GetInt32();

        var language = await client.PutAsJsonAsync($"/api/projects/{project.Id}/language-target", new
        {
            expectedRevision = revision,
            target = new
            {
                language = DocumentationLanguage.JavaScript,
                languageVersion = "ES2024",
                runtimeFamily = "Node",
                stability = DocumentationStability.Stable,
            },
        }, cancellation);
        Assert.True(language.IsSuccessStatusCode,
            (await language.Content.ReadAsStringAsync(cancellation)) + "\n" + string.Join("\n", host.Logs.Entries));
        var languageView = await language.Content.ReadFromJsonAsync<JsonElement>(cancellation);
        Assert.Equal((int)DocumentationLanguage.JavaScript,
            languageView.GetProperty("languageTarget").GetProperty("language").GetInt32());
        var refreshed = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project.Id}", cancellation);
        Assert.Equal((int)DocumentationLanguage.JavaScript,
            refreshed.GetProperty("languageTarget").GetProperty("language").GetInt32());

        var framework = await client.PutAsJsonAsync($"/api/projects/{project.Id}/framework-target", new
        {
            expectedRevision = languageView.GetProperty("revision").GetInt32(),
            target = new { framework = DocumentationFramework.React, frameworkVersion = "19.3.1" },
        }, cancellation);
        Assert.True(framework.IsSuccessStatusCode,
            (await framework.Content.ReadAsStringAsync(cancellation)) + "\n" + string.Join("\n", host.Logs.Entries));
        var view = await framework.Content.ReadFromJsonAsync<JsonElement>(cancellation);

        Assert.Equal((int)DocumentationFramework.React,
            view.GetProperty("frameworkTarget").GetProperty("framework").GetInt32());
        Assert.Equal("19.3.1", view.GetProperty("frameworkTarget").GetProperty("frameworkVersion").GetString());
        Assert.Equal(64, view.GetProperty("frameworkTargetDigest").GetString()!.Length);
    }

    [Fact]
    public async Task Unity_framework_target_is_persisted_only_over_a_CSharp_target()
    {
        using var host = new TestHost();
        using var client = host.CreateAuthenticatedClient();
        var cancellation = TestContext.Current.CancellationToken;
        var project = await host.SeedProjectAsync();
        var current = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project.Id}", cancellation);

        var language = await client.PutAsJsonAsync($"/api/projects/{project.Id}/language-target", new
        {
            expectedRevision = current.GetProperty("revision").GetInt32(),
            target = new
            {
                language = DocumentationLanguage.CSharp,
                languageVersion = "12",
                runtimeFamily = ".NET",
                stability = DocumentationStability.Stable,
            },
        }, cancellation);
        Assert.True(language.IsSuccessStatusCode,
            (await language.Content.ReadAsStringAsync(cancellation)) + "\n" + string.Join("\n", host.Logs.Entries));
        var languageView = await language.Content.ReadFromJsonAsync<JsonElement>(cancellation);

        var framework = await client.PutAsJsonAsync($"/api/projects/{project.Id}/framework-target", new
        {
            expectedRevision = languageView.GetProperty("revision").GetInt32(),
            target = new { framework = DocumentationFramework.Unity, frameworkVersion = "6000.7.1f1" },
        }, cancellation);
        Assert.True(framework.IsSuccessStatusCode,
            (await framework.Content.ReadAsStringAsync(cancellation)) + "\n" + string.Join("\n", host.Logs.Entries));
        var view = await framework.Content.ReadFromJsonAsync<JsonElement>(cancellation);

        Assert.Equal((int)DocumentationFramework.Unity,
            view.GetProperty("frameworkTarget").GetProperty("framework").GetInt32());
        Assert.Equal("6000.7.1f1", view.GetProperty("frameworkTarget").GetProperty("frameworkVersion").GetString());
        Assert.Equal(64, view.GetProperty("frameworkTargetDigest").GetString()!.Length);
    }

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
