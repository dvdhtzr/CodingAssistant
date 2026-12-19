using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

public sealed class TaskBuildEndpointTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<(Project Project, PlanningState Planning, string Url)> SeedAsync(
        string model = TaskAgentContract.QualifiedModel, string[]? paths = null)
    {
        var project = await host.SeedProjectAsync();
        var now = DateTimeOffset.UtcNow;
        var interview = new Interview(project.Id, null, [], []);
        interview.CommitTurn(0, null, model, new InterviewReply("Who are the users?", false), now);
        interview.CommitTurn(1, "Me", model, new InterviewReply("What should it do?", false), now);
        var spec = interview.CommitDraft(3, model, "# Inventory\n\n" + new string('s', 200), now);
        interview.Approve(spec.Version, spec.Sha256, now);
        var planning = new PlanningState(project.Id, interview.ApprovedSpecification, [], []);
        var draft = Complete(planning, now, paths ?? ["src/Program.cs", "src/App.csproj"]);
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        context.AddRange(interview.Added);
        context.AddRange(draft.Added);
        await context.SaveChangesAsync(Token);
        return (project, planning, "/api/projects/" + project.Id);
    }

    private static ProjectDraftState Complete(PlanningState planning, DateTimeOffset now, string[] paths)
    {
        var spec = planning.Specification!;
        var draft = ProjectDraftState.Admit(planning, spec.Version, spec.Sha256, null, now);
        foreach (var path in paths)
        {
            draft.SaveFile(new PlannedProjectFile(path, "Fixture source file"), "Fixture source text", now);
        }

        draft.Finish(success: true, null, now);
        return draft;
    }

    private static string Field(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    [Fact]
    public async Task Authenticated_preview_and_download_bind_exact_bytes_and_current_spec()
    {
        var (project, planning, url) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var preview = await client.GetFromJsonAsync<JsonElement>(url + "/agent-contract-preview", Token);
        using var download = await client.GetAsync(url + "/agent-contract-preview/json", Token);
        var bytes = await download.Content.ReadAsByteArrayAsync(Token);
        using var document = JsonDocument.Parse(bytes);
        var contract = document.RootElement;

        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/json", download.Content.Headers.ContentType?.MediaType);
        Assert.False(preview.GetProperty("executionEnabled").GetBoolean());
        Assert.Equal(Field(preview, "contractSha256"), Sha256Hex.Of(bytes).Value);
        Assert.Equal(project.Id.Value, Field(contract, "taskId"));
        Assert.Equal(project.Objective, Field(contract, "objective"));
        Assert.Equal(planning.Specification!.Sha256, Field(contract, "approvedSpecificationSha256"));
        Assert.Equal(["src/App.csproj", "src/Program.cs"], contract.GetProperty("files").EnumerateArray().Select(x => x.GetString()));
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url + "/agent-contract-preview/json", Token)).StatusCode);
    }

    [Fact]
    public async Task Durable_scope_acknowledgement_is_idempotent_and_start_remains_closed()
    {
        var (_, _, url) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var empty = await client.GetFromJsonAsync<JsonElement>(url + "/task-build", Token);
        Assert.False(empty.GetProperty("available").GetBoolean());
        var request = new { requestId = HexId.New() };
        var prepared = await Json(await client.PostAsJsonAsync(url + "/task-build", request, Token));
        var build = prepared.GetProperty("build");
        var buildUrl = "/api/task-builds/" + Field(build, "id");
        var approval = new { approval = "APPROVE " + Field(build, "contractSha256") };
        Assert.Equal("Prepared", Field(build, "state"));
        Assert.False(build.GetProperty("executionEnabled").GetBoolean());
        Assert.Equal(TaskBuild.Blocker, Field(build, "blocker"));
        var replay = await Json(await client.PostAsJsonAsync(url + "/task-build", request, Token));
        Assert.Equal(Field(build, "id"), Field(replay.GetProperty("build"), "id"));
        Assert.Single(replay.GetProperty("events").EnumerateArray());

        await Refused(await client.PostAsync(buildUrl + "/start", null, Token), HttpStatusCode.Conflict, "INVALID_STATE");
        await Refused(await client.PostAsJsonAsync(buildUrl + "/scope-acknowledgement", new { approval = "wrong" }, Token),
            HttpStatusCode.Conflict, "APPROVAL_MISMATCH");
        var acknowledged = await Json(await client.PostAsJsonAsync(buildUrl + "/scope-acknowledgement", approval, Token));
        Assert.Equal("ScopeAcknowledged", Field(acknowledged.GetProperty("build"), "state"));
        Assert.False(acknowledged.GetProperty("build").GetProperty("executionEnabled").GetBoolean());
        var again = await Json(await client.PostAsJsonAsync(buildUrl + "/scope-acknowledgement", approval, Token));
        Assert.Equal(2, again.GetProperty("events").GetArrayLength());
        await Refused(await client.PostAsync(buildUrl + "/start", null, Token), HttpStatusCode.ServiceUnavailable, "EXECUTION_UNAVAILABLE");
        var page = await client.GetFromJsonAsync<JsonElement>(buildUrl + "/events?after=1&limit=1", Token);
        Assert.Equal(2, page.GetProperty("nextCursor").GetInt32());
        Assert.Equal("TaskScopeAcknowledged", Field(Assert.Single(page.GetProperty("events").EnumerateArray()), "kind"));
        await Refused(await client.GetAsync(buildUrl + "/events?limit=101", Token), HttpStatusCode.BadRequest, "INVALID_INPUT");

        var saved = await client.GetFromJsonAsync<JsonElement>(buildUrl, Token);
        Assert.Equal("ScopeAcknowledged", Field(saved.GetProperty("build"), "state"));
        var latest = await client.GetFromJsonAsync<JsonElement>(url + "/task-build", Token);
        Assert.Equal(Field(build, "id"), Field(latest.GetProperty("snapshot").GetProperty("build"), "id"));
    }

    [Fact]
    public async Task A_replaced_manifest_invalidates_acknowledgement_and_start_but_not_cancel()
    {
        var (_, planning, url) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var request = new { requestId = HexId.New() };
        var prepared = (await Json(await client.PostAsJsonAsync(url + "/task-build", request, Token))).GetProperty("build");
        var buildUrl = "/api/task-builds/" + Field(prepared, "id");
        var approval = new { approval = "APPROVE " + Field(prepared, "contractSha256") };
        await Json(await client.PostAsJsonAsync(buildUrl + "/scope-acknowledgement", approval, Token));

        var replacement = Complete(planning, DateTimeOffset.UtcNow.AddSeconds(1), ["Different.csproj", "Different.cs"]);
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            context.AddRange(replacement.Added);
            await context.SaveChangesAsync(Token);
        }

        await Refused(await client.PostAsJsonAsync(url + "/task-build", request, Token), HttpStatusCode.Conflict, "IDEMPOTENCY_CONFLICT");
        await Refused(await client.PostAsync(buildUrl + "/start", null, Token), HttpStatusCode.Conflict, "SPECIFICATION_CONFLICT");
        await Refused(await client.PostAsJsonAsync(buildUrl + "/scope-acknowledgement", approval, Token),
            HttpStatusCode.Conflict, "SPECIFICATION_CONFLICT");
        var cancelled = await Json(await client.PostAsync(buildUrl + "/cancel", null, Token));
        Assert.Equal("Cancelled", Field(cancelled.GetProperty("build"), "state"));
        var replay = await Json(await client.PostAsync(buildUrl + "/cancel", null, Token));
        Assert.Equal(["TaskScopePrepared", "TaskScopeAcknowledged", "TaskScopeCancelled"],
            replay.GetProperty("events").EnumerateArray().Select(e => Field(e, "kind")));
        await Refused(await client.PostAsync(buildUrl + "/start", null, Token), HttpStatusCode.Conflict, "INVALID_STATE");
    }

    [Fact]
    public async Task Unsupported_profile_model_and_cross_project_request_id_are_refused()
    {
        var (_, _, web) = await SeedAsync(paths: ["index.html"]);
        var (_, _, unqualified) = await SeedAsync("qwen2.5-coder:14b");
        var (_, _, first) = await SeedAsync();
        var (_, _, second) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var request = new { requestId = HexId.New() };
        await Refused(await client.PostAsJsonAsync(web + "/task-build", request, Token), HttpStatusCode.BadRequest, "TASK_PROFILE_UNSUPPORTED");
        await Refused(await client.GetAsync(unqualified + "/agent-contract-preview", Token), HttpStatusCode.BadRequest, "MODEL_NOT_QUALIFIED");
        await Json(await client.PostAsJsonAsync(first + "/task-build", request, Token));
        await Refused(await client.PostAsJsonAsync(second + "/task-build", request, Token), HttpStatusCode.Conflict, "IDEMPOTENCY_CONFLICT");
    }

    [Fact]
    public async Task Superseded_specification_blocks_a_previously_acknowledged_scope()
    {
        var (project, _, url) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var prepared = (await Json(await client.PostAsJsonAsync(url + "/task-build", new { requestId = HexId.New() }, Token)))
            .GetProperty("build");
        var buildUrl = "/api/task-builds/" + Field(prepared, "id");
        await Json(await client.PostAsJsonAsync(buildUrl + "/scope-acknowledgement",
            new { approval = "APPROVE " + Field(prepared, "contractSha256") }, Token));
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE specifications SET status = 'Superseded' WHERE project_id = {project.Id.Value}", Token);
        }

        await Refused(await client.GetAsync(url + "/agent-contract-preview", Token), HttpStatusCode.Conflict, "SPECIFICATION_CONFLICT");
        await Refused(await client.PostAsync(buildUrl + "/start", null, Token), HttpStatusCode.Conflict, "SPECIFICATION_CONFLICT");
    }

    [Fact]
    public async Task Owner_scope_and_forged_execution_flags_cannot_dispatch_or_create_inference()
    {
        var (project, _, url) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        using var anonymous = host.CreateClient();
        var request = new { requestId = HexId.New(), executionEnabled = true, verified = true };
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsJsonAsync(url + "/task-build", request, Token)).StatusCode);

        var prepared = (await Json(await client.PostAsJsonAsync(url + "/task-build", request, Token))).GetProperty("build");
        var buildUrl = "/api/task-builds/" + Field(prepared, "id");
        var approval = new { approval = "APPROVE " + Field(prepared, "contractSha256"), executionEnabled = true };
        Assert.False(prepared.GetProperty("executionEnabled").GetBoolean());

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsJsonAsync(buildUrl + "/scope-acknowledgement", approval, Token)).StatusCode);
        await Refused(await client.PostAsJsonAsync(buildUrl + "/start", request, Token),
            HttpStatusCode.Conflict, "INVALID_STATE");
        var acknowledged = await Json(await client.PostAsJsonAsync(buildUrl + "/scope-acknowledgement", approval, Token));
        Assert.False(acknowledged.GetProperty("build").GetProperty("executionEnabled").GetBoolean());

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsJsonAsync(buildUrl + "/start", request, Token)).StatusCode);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await Refused(await client.PostAsJsonAsync(buildUrl + "/start", request, Token),
                HttpStatusCode.ServiceUnavailable, "EXECUTION_UNAVAILABLE");
        }

        var saved = await client.GetFromJsonAsync<JsonElement>(buildUrl, Token);
        Assert.Equal("ScopeAcknowledged", Field(saved.GetProperty("build"), "state"));
        Assert.False(saved.GetProperty("build").GetProperty("executionEnabled").GetBoolean());
        Assert.Equal(["TaskScopePrepared", "TaskScopeAcknowledged"],
            saved.GetProperty("events").EnumerateArray().Select(e => Field(e, "kind")));
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.False(await context.Jobs.AnyAsync(j => j.ProjectId == project.Id, Token));
        Assert.False(await context.InferenceLeases.AnyAsync(l => l.ProjectId == project.Id, Token));
        Assert.False(await context.EngineeringRuns.AnyAsync(r => r.ProjectId == project.Id, Token));
        Assert.Equal(1, await context.TaskBuilds.CountAsync(b => b.ProjectId == project.Id, Token));
    }

}
