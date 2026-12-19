using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

public sealed class M1ExecutionEndpointTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Field(JsonElement value, string name) => value.GetProperty(name).GetString()!;

    private static async Task<(string Url, string Hash)> ApprovedAsync(HttpClient client)
    {
        var project = await Json(await client.PostAsJsonAsync("/api/projects", new { requestId = HexId.New(), title = "M1 fixture", objective = "Test objective" }, Token));
        var url = "/api/projects/" + Field(project, "id");
        var plan = await Json(await client.PostAsJsonAsync(url + "/plans", new { expectedVersion = 0, summary = "Repair fixture" }, Token));
        var hash = Field(plan, "planHash");
        await Json(await client.PostAsJsonAsync(url + "/approvals", new { version = 1, approval = "APPROVE " + hash }, Token));
        return (url, hash);
    }

    private static async Task<JsonElement> CreateAsync(HttpClient client, string url, string hash, string? requestId = null) =>
        await Json(await client.PostAsJsonAsync(url + "/runs", new { planVersion = 1, planHash = hash, requestId = requestId ?? HexId.New() }, Token));

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> FixtureHost() =>
        host.Alongside(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IM1PreviewSource>(new FixedPreview())));

    private static HttpClient FixtureClient(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> fixture)
    {
        var client = fixture.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestHost.OwnerToken);
        return client;
    }

    [Fact]
    public async Task Plan_and_intent_require_exact_current_approval_and_idempotency()
    {
        using var client = host.CreateAuthenticatedClient();
        var project = await host.SeedProjectAsync();
        var url = "/api/projects/" + project.Id;
        var plan = await Json(await client.PostAsJsonAsync(url + "/plans", new { expectedVersion = 0, summary = "Repair fixture" }, Token));
        var hash = Field(plan, "planHash");
        var key = HexId.New();
        var request = new { planVersion = 1, planHash = hash, requestId = key };
        await Refused(await client.PostAsJsonAsync(url + "/runs", request, Token), HttpStatusCode.Conflict, "PLAN_NOT_APPROVED");
        await Refused(await client.PostAsJsonAsync(url + "/approvals", new { version = 1, approval = "wrong" }, Token),
            HttpStatusCode.Conflict, "APPROVAL_MISMATCH");
        var approved = await Json(await client.PostAsJsonAsync(url + "/approvals", new { version = 1, approval = "APPROVE " + hash }, Token));
        Assert.False(approved.GetProperty("executionEnabled").GetBoolean());
        var created = await CreateAsync(client, url, hash, key);
        var repeated = await CreateAsync(client, url, hash, key);
        Assert.Equal(Field(created, "id"), Field(repeated, "id"));
        Assert.Equal(1, repeated.GetProperty("lastSequence").GetInt64());
        Assert.False(repeated.GetProperty("executionEnabled").GetBoolean());
        var (other, otherHash) = await ApprovedAsync(client);
        await Refused(await client.PostAsJsonAsync(other + "/runs", new { planVersion = 1, planHash = otherHash, requestId = key }, Token),
            HttpStatusCode.Conflict, "IDEMPOTENCY_CONFLICT");
        await Refused(await client.PostAsJsonAsync(url + "/runs", new { planVersion = 1, planHash = new string('0', 64), requestId = key }, Token),
            HttpStatusCode.Conflict, "IDEMPOTENCY_CONFLICT");
        Assert.Single((await client.GetFromJsonAsync<JsonElement>(url + "/runs", Token)).EnumerateArray());
        var runUrl = "/api/runs/" + Field(created, "id");
        await Refused(await client.PostAsync(runUrl + "/execution-cancel", null, Token), HttpStatusCode.NotFound, "NOT_FOUND");
        await Json(await client.PostAsync(runUrl + "/cancel", null, Token));
        var cancelled = await Json(await client.PostAsync(runUrl + "/cancel", null, Token));
        Assert.Equal("Cancelled", Field(cancelled, "state"));
        Assert.Equal(2, cancelled.GetProperty("lastSequence").GetInt64());
    }

    [Fact]
    public async Task Concurrent_identical_intent_creates_return_one_durable_idempotent_run()
    {
        using var client = host.CreateAuthenticatedClient();
        var (url, hash) = await ApprovedAsync(client);
        var requestId = HexId.New();
        var request = new { planVersion = 1, planHash = hash, requestId };

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            client.PostAsJsonAsync(url + "/runs", request, Token)));
        var payloads = await Task.WhenAll(responses.Select(async response =>
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Token));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        }));

        Assert.Single(payloads.Select(payload => Field(payload, "id")).Distinct(StringComparer.Ordinal));
        Assert.All(payloads, payload => Assert.Equal(1, payload.GetProperty("lastSequence").GetInt64()));
        var runs = await client.GetFromJsonAsync<JsonElement>(url + "/runs", Token);
        Assert.Single(runs.EnumerateArray());
    }

    [Fact]
    public async Task Concurrent_creates_reusing_a_request_id_across_projects_keep_one_winner_and_refuse_the_rest()
    {
        using var client = host.CreateAuthenticatedClient();
        var projects = new[] { await ApprovedAsync(client), await ApprovedAsync(client) };
        var requestId = HexId.New();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => client.PostAsJsonAsync(
            projects[i % 2].Url + "/runs", new { planVersion = 1, planHash = projects[i % 2].Hash, requestId }, Token)));

        var winner = responses[0].IsSuccessStatusCode ? 0 : 1;
        for (var i = 0; i < responses.Length; i++)
        {
            if (i % 2 == winner)
            {
                await Json(responses[i]);
            }
            else
            {
                await Refused(responses[i], HttpStatusCode.Conflict, "IDEMPOTENCY_CONFLICT");
            }
        }

        Assert.Single((await client.GetFromJsonAsync<JsonElement>(projects[winner].Url + "/runs", Token)).EnumerateArray());
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>(projects[1 - winner].Url + "/runs", Token)).EnumerateArray());
    }

    [Fact]
    public async Task Default_host_never_accepts_a_caller_supplied_executable_plan()
    {
        using var client = host.CreateAuthenticatedClient();
        var (url, hash) = await ApprovedAsync(client);
        var run = await CreateAsync(client, url, hash);
        var runUrl = "/api/runs/" + Field(run, "id");
        await Refused(await client.PostAsJsonAsync(runUrl + "/execution-plan", new { planHash = hash, executionEnabled = true }, Token),
            HttpStatusCode.ServiceUnavailable, "EXECUTION_UNAVAILABLE");
        await Refused(await client.GetAsync(runUrl + "/execution-plan", Token), HttpStatusCode.NotFound, "NOT_FOUND");
        await Refused(await client.PostAsJsonAsync(runUrl + "/execution-authorization", new { approval = "APPROVE " + hash }, Token),
            HttpStatusCode.NotFound, "NOT_FOUND");
        await Refused(await client.PostAsync(runUrl + "/start", null, Token), HttpStatusCode.NotFound, "NOT_FOUND");
        var saved = await client.GetFromJsonAsync<JsonElement>(runUrl, Token);
        Assert.Equal("AwaitingExecutionAuthorization", Field(saved, "state"));
        Assert.Equal(1, saved.GetProperty("lastSequence").GetInt64());
    }

    [Fact]
    public async Task Host_owned_preview_and_approval_are_durable_but_start_cannot_dispatch()
    {
        using var fixture = FixtureHost();
        using var client = FixtureClient(fixture);
        var (url, hash) = await ApprovedAsync(client);
        var run = await CreateAsync(client, url, hash);
        var id = Field(run, "id");
        var runUrl = "/api/runs/" + id;
        var preview = await Json(await client.PostAsync(runUrl + "/execution-plan", null, Token));
        var executableHash = Field(preview, "planHash");
        Assert.NotEqual(hash, executableHash);
        Assert.Equal("Previewed", Field(preview, "state"));
        await Refused(await client.PostAsJsonAsync(runUrl + "/execution-authorization", new { approval = "APPROVE " + hash }, Token),
            HttpStatusCode.Conflict, "APPROVAL_MISMATCH");
        await Refused(await client.PostAsync(runUrl + "/start", null, Token), HttpStatusCode.Conflict, "INVALID_STATE");
        var approval = new { approval = "APPROVE " + executableHash };
        await Json(await client.PostAsJsonAsync(runUrl + "/execution-authorization", approval, Token));
        await Json(await client.PostAsJsonAsync(runUrl + "/execution-authorization", approval, Token));
        await Json(await client.PostAsync(runUrl + "/execution-plan", null, Token));
        await Refused(await client.PostAsync(runUrl + "/start", null, Token), HttpStatusCode.ServiceUnavailable, "EXECUTION_UNAVAILABLE");
        await Refused(await client.PostAsync(runUrl + "/start", null, Token), HttpStatusCode.ServiceUnavailable, "EXECUTION_UNAVAILABLE");
        var page = await client.GetFromJsonAsync<JsonElement>(runUrl + "/events?after=1&limit=1", Token);
        Assert.Equal("ExecutionPlanPrepared", Field(Assert.Single(page.GetProperty("events").EnumerateArray()), "kind"));
        Assert.Equal(2, page.GetProperty("nextCursor").GetInt64());
        var saved = await client.GetFromJsonAsync<JsonElement>(runUrl, Token);
        Assert.Equal("Authorized", Field(saved, "state"));
        Assert.Equal(3, saved.GetProperty("lastSequence").GetInt64());
        Assert.False(saved.GetProperty("executionEnabled").GetBoolean());
        var persisted = await client.GetFromJsonAsync<JsonElement>(runUrl + "/execution-plan", Token);
        Assert.Equal(executableHash, Field(persisted, "planHash"));
        // The fixture host shares the same private DB; use a fresh context, not the tracked aggregate.
        await using var context = await fixture.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var projectId = ProjectId.Parse(Field(run, "taskId"));
        Assert.False(await context.Jobs.AnyAsync(j => j.ProjectId == projectId, Token));
        Assert.False(await context.InferenceLeases.AnyAsync(l => l.ProjectId == projectId, Token));
        Assert.False(await context.EngineeringRuns.AnyAsync(r => r.ProjectId == projectId, Token));
    }

    [Fact]
    public async Task Superseded_plan_revokes_approval_but_allows_idempotent_cancellation()
    {
        using var fixture = FixtureHost();
        using var client = FixtureClient(fixture);
        var (url, hash) = await ApprovedAsync(client);
        var key = HexId.New();
        var run = await CreateAsync(client, url, hash, key);
        var runUrl = "/api/runs/" + Field(run, "id");
        var preview = await Json(await client.PostAsync(runUrl + "/execution-plan", null, Token));
        var approval = new { approval = "APPROVE " + Field(preview, "planHash") };
        await Json(await client.PostAsJsonAsync(runUrl + "/execution-authorization", approval, Token));
        await Json(await client.PostAsJsonAsync(url + "/plans", new { expectedVersion = 1, summary = "Changed intent" }, Token));
        await Refused(await client.PostAsJsonAsync(runUrl + "/execution-authorization", approval, Token),
            HttpStatusCode.Conflict, "PLAN_NOT_APPROVED");
        await Refused(await client.PostAsync(runUrl + "/start", null, Token), HttpStatusCode.Conflict, "PLAN_NOT_APPROVED");
        await Refused(await client.PostAsync(runUrl + "/cancel", null, Token), HttpStatusCode.Conflict, "INVALID_STATE");
        var cancelled = await Json(await client.PostAsync(runUrl + "/execution-cancel", null, Token));
        Assert.Equal("Cancelled", Field(cancelled, "state"));
        Assert.False((await client.GetFromJsonAsync<JsonElement>(runUrl, Token)).GetProperty("planCurrent").GetBoolean());
        var replay = await CreateAsync(client, url, hash, key);
        Assert.Equal(Field(run, "id"), Field(replay, "id"));
        Assert.Equal("Cancelled", Field(replay, "state"));
        await Json(await client.PostAsync(runUrl + "/execution-cancel", null, Token));
        var events = await client.GetFromJsonAsync<JsonElement>(runUrl + "/events", Token);
        Assert.Equal(["IntentCreated", "ExecutionPlanPrepared", "ExecutionAuthorized", "ExecutionCancelled"],
            events.GetProperty("events").EnumerateArray().Select(e => Field(e, "kind")));
        await Refused(await client.GetAsync(runUrl + "/events?limit=101", Token), HttpStatusCode.BadRequest, "INVALID_CURSOR");
    }

    [Fact]
    public async Task Transaction_rejects_preview_acquired_before_a_plan_change()
    {
        using var client = host.CreateAuthenticatedClient();
        var (url, hash) = await ApprovedAsync(client);
        var run = await CreateAsync(client, url, hash);
        var id = Field(run, "id");
        var store = host.Services.GetRequiredService<IM1IntentStore>();
        var snapshot = await store.GetAsync(id, Token);
        var preview = await new FixedPreview().ReadAsync(snapshot, Token);
        await Json(await client.PostAsJsonAsync(url + "/plans", new { expectedVersion = 1, summary = "New scope" }, Token));
        var failure = await Assert.ThrowsAsync<Domain.DomainException>(() =>
            store.PrepareAsync(id, preview, DateTimeOffset.UtcNow, Token));
        Assert.Equal("PLAN_NOT_APPROVED", failure.Error.Code);
        var saved = await store.GetAsync(id, Token);
        Assert.Equal("AwaitingExecutionAuthorization", saved.State);
        Assert.Equal(1, saved.LastSequence);
    }

    [Fact]
    public async Task Database_rejects_an_intent_bound_to_a_nonexistent_plan_version()
    {
        using var client = host.CreateAuthenticatedClient();
        var (url, hash) = await ApprovedAsync(client);
        var run = await CreateAsync(client, url, hash);
        var id = Field(run, "id");
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var failure = await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            context.Database.ExecuteSqlInterpolatedAsync($"UPDATE m1_run_intents SET plan_version = 999 WHERE id = {id}", Token));
        Assert.Contains("FOREIGN KEY", failure.Message, StringComparison.OrdinalIgnoreCase);
        var persisted = await context.M1RunIntents.AsNoTracking().SingleAsync(r => r.Id == id, Token);
        Assert.Equal(1, persisted.PlanVersion);
    }

    [Fact]
    public async Task M1_result_requires_saved_plan_and_never_invents_success()
    {
        using var fixture = FixtureHost();
        using var client = FixtureClient(fixture);
        var (url, hash) = await ApprovedAsync(client);
        var run = await CreateAsync(client, url, hash);
        var runUrl = "/api/runs/" + Field(run, "id");
        await Refused(await client.GetAsync(runUrl + "/result", Token), HttpStatusCode.NotFound, "NOT_FOUND");
        var preview = await Json(await client.PostAsync(runUrl + "/execution-plan", null, Token));
        var result = await Json(await client.GetAsync(runUrl + "/result", Token));
        Assert.Equal(Field(preview, "planHash"), Field(result, "planHash"));
        Assert.False(result.GetProperty("available").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("result").ValueKind);
        Assert.False(result.GetProperty("executionEnabled").GetBoolean());
        Assert.False(result.GetProperty("recoveryRequired").GetBoolean());
        await Refused(await client.PostAsync(runUrl + "/execution-recover", null, Token), HttpStatusCode.Conflict, "INVALID_STATE");
        using var anonymous = fixture.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(runUrl + "/result", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(runUrl + "/execution-recover", null, Token)).StatusCode);
    }

    [Theory]
    [InlineData("Starting")]
    [InlineData("Running")]
    [InlineData("Cancelling")]
    public async Task M1_restart_blocks_active_intent_and_does_not_infer_cleanup(string previous)
    {
        using var fixture = FixtureHost();
        using var client = FixtureClient(fixture);
        var (url, hash) = await ApprovedAsync(client);
        var run = await CreateAsync(client, url, hash);
        var id = Field(run, "id");
        var runUrl = "/api/runs/" + id;
        var preview = await Json(await client.PostAsync(runUrl + "/execution-plan", null, Token));
        await Json(await client.PostAsJsonAsync(runUrl + "/execution-authorization",
            new { approval = "APPROVE " + Field(preview, "planHash") }, Token));
        // Emulate a stranded active state in storage, not an actual run.
        var factory = fixture.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var context = await factory.CreateDbContextAsync(Token))
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE m1_run_intents SET state = {previous} WHERE id = {id}", Token);
        }

        var service = fixture.Services.GetRequiredService<M1IntentService>();
        await service.RecoverInterruptedAsync(Token);
        await service.RecoverInterruptedAsync(Token);
        var result = await Json(await client.GetAsync(runUrl + "/result", Token));
        Assert.Equal("RecoveryBlocked", Field(result, "state"));
        Assert.True(result.GetProperty("recoveryRequired").GetBoolean());
        Assert.False(result.GetProperty("available").GetBoolean());
        await Refused(await client.PostAsJsonAsync(runUrl + "/execution-recover", new { cleanupConfirmed = true }, Token),
            HttpStatusCode.ServiceUnavailable, "EXECUTION_UNAVAILABLE");
        await Refused(await client.PostAsync(runUrl + "/start", null, Token), HttpStatusCode.Conflict, "INVALID_STATE");
        await Refused(await client.PostAsync(runUrl + "/execution-cancel", null, Token), HttpStatusCode.Conflict, "INVALID_STATE");
        var events = await Json(await client.GetAsync(runUrl + "/events", Token));
        Assert.Equal(["IntentCreated", "ExecutionPlanPrepared", "ExecutionAuthorized", "ExecutionRecoveryBlocked"],
            events.GetProperty("events").EnumerateArray().Select(e => Field(e, "kind")));
    }

    [Fact]
    public async Task Actual_host_restart_recovers_durable_active_intent_once_without_replay()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ca-m1-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            string runId;
            using (var first = TestHost.Open(directory, retainDataDirectory: true,
                       qualificationServices: services => services.AddSingleton<IM1PreviewSource>(new FixedPreview())))
            {
                using var client = first.CreateAuthenticatedClient();
                var (url, hash) = await ApprovedAsync(client);
                var run = await CreateAsync(client, url, hash);
                runId = Field(run, "id");
                var runUrl = "/api/runs/" + runId;
                var preview = await Json(await client.PostAsync(runUrl + "/execution-plan", null, Token));
                await Json(await client.PostAsJsonAsync(runUrl + "/execution-authorization",
                    new { approval = "APPROVE " + Field(preview, "planHash") }, Token));

                // The real host has persisted the exact approval. The execution adapter is
                // intentionally unavailable, so this test models an abrupt host loss at the
                // first active lifecycle state by changing only the durable state row.
                await using var context = await first.Services.GetRequiredService<IDbContextFactory<AppDbContext>>()
                    .CreateDbContextAsync(Token);
                const string activeState = "Running";
                await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE m1_run_intents SET state = {activeState} WHERE id = {runId}", Token);
            }

            // Opening a new real WebApplicationFactory runs the same startup initialization
            // used by the API process. Recovery must fence the run, never replay it, and
            // append exactly one durable recovery event.
            using (var restarted = TestHost.Open(directory, retainDataDirectory: true,
                       qualificationServices: services => services.AddSingleton<IM1PreviewSource>(new FixedPreview())))
            {
                using var client = restarted.CreateAuthenticatedClient();
                var runUrl = "/api/runs/" + runId;
                var result = await Json(await client.GetAsync(runUrl + "/result", Token));
                Assert.Equal("RecoveryBlocked", Field(result, "state"));
                Assert.True(result.GetProperty("recoveryRequired").GetBoolean());
                Assert.False(result.GetProperty("available").GetBoolean());
                Assert.False(result.GetProperty("executionEnabled").GetBoolean());

                await Refused(await client.PostAsync(runUrl + "/start", null, Token),
                    HttpStatusCode.Conflict, "INVALID_STATE");
                await Refused(await client.PostAsJsonAsync(runUrl + "/execution-recover",
                    new { cleanupConfirmed = true }, Token), HttpStatusCode.ServiceUnavailable, "EXECUTION_UNAVAILABLE");

                var events = await Json(await client.GetAsync(runUrl + "/events", Token));
                Assert.Equal(["IntentCreated", "ExecutionPlanPrepared", "ExecutionAuthorized", "ExecutionRecoveryBlocked"],
                    events.GetProperty("events").EnumerateArray().Select(e => Field(e, "kind")));
                Assert.Equal(4, events.GetProperty("nextCursor").GetInt64());
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private sealed class FixedPreview : IM1PreviewSource
    {
        public Task<M1HostPreview> ReadAsync(M1RunView run, CancellationToken cancellation)
        {
            var plan = JsonSerializer.SerializeToElement(new
            {
                schema_version = 1,
                stage = "M1.12",
                assignment = "repair fixed C# compiler errors in disposable api/Program.cs",
                fixture = "02-build-repair",
                fixture_sha256 = new string('a', 64),
                manifest_sha256 = new string('b', 64),
                model = "qwen3.5:4b",
                model_digest = new string('c', 64),
                image_id = new string('d', 64),
                evaluator_image_id = new string('e', 64),
                source_sha256 = new string('f', 64),
                writable_files = new[] { "api/Program.cs" },
                gateway_method = "codingassistant.coding.run",
                no_cloud = true,
                no_git_remote = true,
                control = new { task_id = run.TaskId, run_id = run.Id, plan_version = run.PlanVersion, plan_hash = run.PlanHash },
            });
            return Task.FromResult(new M1HostPreview(plan, Sha256Hex.Of(CanonicalJson.Canonicalize(plan)).Value));
        }
    }
}
