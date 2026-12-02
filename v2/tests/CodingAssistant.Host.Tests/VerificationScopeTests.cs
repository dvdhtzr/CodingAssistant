using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class VerificationScopeTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Field(JsonElement value, string name) => value.GetProperty(name).GetString()!;

    private async Task<(ProjectId Project, string Run, string Lease)> SeedAsync(bool proven = true, string html = "<!doctype html><html><body><h1>Notes</h1></body></html>")
    {
        var project = await host.SeedProjectAsync();
        var now = DateTimeOffset.UtcNow;
        var interview = PlanningScenario.ApprovedInterview(project.Id, now);
        var planning = new PlanningState(project.Id, interview.ApprovedSpecification, [], []);
        PlanningScenario.ApprovedPlan(planning, now);
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var context = await factory.CreateDbContextAsync(Token))
        {
            context.AddRange(interview.Added);
            context.AddRange(planning.Added);
            await context.SaveChangesAsync(Token);
        }

        var store = host.Services.GetRequiredService<Application.Engineering.IEngineeringStore>();
        var admitted = await store.AdmitAsync(project.Id, a => Task.FromResult(
            EngineeringRunState.Admit(a.Planning, PlanningScenario.Model, now)), Token);
        string firstLease = "";
        foreach (var item in planning.LatestPlan!.Outline.Tasks)
        {
            var snapshot = await store.LoadAsync(project.Id, admitted.Run.Id, Token);
            var response = Sha256Hex.Of("response:" + item.Id).Value;
            var lease = InferenceLease.Start(project.Id, AgentRole.SoftwareEngineer,
                EngineeringRunState.ReferenceFor(admitted.Run.Id, item.Id), snapshot.SourceFingerprint(), PlanningScenario.Model, now);
            lease.Observe(new ResponseObservation(Sha256Hex.Of("model").Value, Sha256Hex.Of("model").Value, response));
            lease.Finish(InferenceLeaseState.ResponseAccepted, now);
            await using (var context = await factory.CreateDbContextAsync(Token))
            {
                context.InferenceLeases.Add(lease);
                await context.SaveChangesAsync(Token);
            }

            if (firstLease.Length == 0)
            {
                firstLease = lease.Id;
            }

            await store.UpdateAsync(project.Id, admitted.Run.Id, (state, _) =>
            {
                state.StartTask(item.Id, now);
                state.CompleteTask(item.Id, new EngineeringChangeSet("Save exact fixture source.",
                    [new EngineeringFileChange("index.html", "Browser entry",
                        html)], []), now, proven ? response : null);
                return (true, (AtlasLedgerEntry?)null);
            }, Token);
        }

        await store.UpdateAsync(project.Id, admitted.Run.Id, (state, _) =>
        {
            state.Finish(true, null, now);
            return (true, (AtlasLedgerEntry?)null);
        }, Token);
        return (project.Id, admitted.Run.Id, firstLease);
    }

    private static string Url(ProjectId project, string run) => $"/api/projects/{project}/engineering-runs/{run}/verification-scope";

    [Fact]
    public async Task Current_complete_source_has_stable_non_executable_scope_and_lineage()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var url = Url(project, run);
        var first = await client.GetFromJsonAsync<JsonElement>(url, Token);
        var second = await client.GetFromJsonAsync<JsonElement>(url, Token);
        Assert.Equal("SCOPE_CANDIDATE", Field(first, "status"));
        Assert.Equal("GENERATED_NOT_TESTED", Field(first, "verificationStatus"));
        Assert.False(first.GetProperty("executionEnabled").GetBoolean());
        Assert.True(Sha256Hex.IsValid(Field(first, "scopeSha256")));
        Assert.True(Sha256Hex.IsValid(Field(first, "lineageSha256")));
        Assert.Equal(Field(first, "scopeSha256"), Field(second, "scopeSha256"));
        Assert.Equal(Field(first, "lineageSha256"), Field(second, "lineageSha256"));
        Assert.Equal(Field(first, "reviewBindingSha256"), Field(second, "reviewBindingSha256"));
        Assert.Empty(first.GetProperty("blockers").EnumerateArray());
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url, Token)).StatusCode);
        var other = await host.SeedProjectAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Url(other.Id, run), Token)).StatusCode);
    }

    [Fact]
    public async Task Unproven_writes_never_get_a_scope_digest()
    {
        var (project, run, _) = await SeedAsync(proven: false);
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        Assert.Equal("BLOCKED", Field(scope, "status"));
        Assert.Contains(scope.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "SOURCE_LINEAGE_INCOMPLETE");
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("scopeSha256").ValueKind);
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("reviewBindingSha256").ValueKind);
    }

    [Fact]
    public async Task Accepted_response_change_changes_lineage_and_review_binding_not_source()
    {
        var (project, run, lease) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var url = Url(project, run);
        var first = await client.GetFromJsonAsync<JsonElement>(url, Token);
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ResponseSha256, Sha256Hex.Of("changed response").Value), Token);
        }

        var second = await client.GetFromJsonAsync<JsonElement>(url, Token);
        Assert.Equal("SCOPE_CANDIDATE", Field(second, "status"));
        Assert.Equal(Field(first, "sourceFingerprint"), Field(second, "sourceFingerprint"));
        Assert.Equal(Field(first, "scopeSha256"), Field(second, "scopeSha256"));
        Assert.NotEqual(Field(first, "lineageSha256"), Field(second, "lineageSha256"));
        Assert.NotEqual(Field(first, "reviewBindingSha256"), Field(second, "reviewBindingSha256"));
    }

    [Fact]
    public async Task Changed_source_bytes_invalidate_scope_even_when_saved_hash_is_unchanged()
    {
        var (project, run, _) = await SeedAsync();
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.EngineeringRunFiles.Where(f => f.RunId == run).ExecuteUpdateAsync(
                setters => setters.SetProperty(f => f.Content, "<!doctype html><html><body>Changed</body></html>"), Token);
        }

        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        Assert.Equal("BLOCKED", Field(scope, "status"));
        Assert.Contains(scope.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "SOURCE_FILE_HASH_MISMATCH");
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("reviewBindingSha256").ValueKind);
    }

    [Fact]
    public async Task Later_run_blocks_old_scope_and_running_run_cannot_be_a_candidate()
    {
        var (project, run, _) = await SeedAsync();
        var store = host.Services.GetRequiredService<Application.Engineering.IEngineeringStore>();
        var next = await store.AdmitAsync(project, a => Task.FromResult(
            EngineeringRunState.Admit(a.Planning, PlanningScenario.Model, DateTimeOffset.UtcNow.AddMinutes(1))), Token);
        using var client = host.CreateAuthenticatedClient();
        var old = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        var running = await client.GetFromJsonAsync<JsonElement>(Url(project, next.Run.Id), Token);
        Assert.Contains(old.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "SOURCE_NOT_LATEST");
        Assert.Contains(running.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "SOURCE_NOT_COMPLETE");
        Assert.Equal(JsonValueKind.Null, old.GetProperty("scopeSha256").ValueKind);
        Assert.Equal(JsonValueKind.Null, running.GetProperty("scopeSha256").ValueKind);
    }
    [Theory]
    [InlineData("../outside.html", "UNSAFE_OR_DUPLICATE_FILE_PATH")]
    [InlineData("program.cs", "SOURCE_EXTENSION_OUT_OF_PROFILE")]
    [InlineData("other.html", "MISSING_ROOT_INDEX_HTML")]
    public async Task Mutated_file_paths_cannot_enter_scope(string path, string blocker)
    {
        var (project, run, _) = await SeedAsync();
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE engineering_run_files SET path = {path} WHERE run_id = {run}", Token);
        }

        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        Assert.Equal("BLOCKED", Field(scope, "status"));
        Assert.Contains(scope.GetProperty("blockers").EnumerateArray(), b => b.GetString() == blocker);
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("reviewBindingSha256").ValueKind);
    }

    [Fact]
    public async Task Complete_proven_source_with_preflight_findings_is_blocked()
    {
        var (project, run, _) = await SeedAsync(html: "<!doctype html><html><body><script src=\"missing.js\"></script></body></html>");
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        Assert.True(Sha256Hex.IsValid(Field(scope, "lineageSha256")));
        Assert.Contains(scope.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "STATIC_SOURCE_PREFLIGHT_HAS_FINDINGS");
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("reviewBindingSha256").ValueKind);
    }

    [Fact]
    public async Task Superseded_plan_blocks_an_otherwise_complete_scope()
    {
        var (project, run, _) = await SeedAsync();
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE implementation_plans SET status = 'Superseded' WHERE project_id = {project.Value}", Token);
        }

        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        Assert.Contains(scope.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "APPROVED_PLAN_MISMATCH");
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("reviewBindingSha256").ValueKind);
    }

    [Fact]
    public async Task Smoke_consent_requires_exact_scope_lineage_and_isolation_but_cannot_dispatch()
    {
        var (project, run, lease) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        var url = $"/api/projects/{project}/engineering-runs/{run}/source-smoke";
        var scopeHash = Field(scope, "scopeSha256");
        var reviewHash = Field(scope, "reviewBindingSha256");
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(url,
            new { scopeSha256 = scopeHash, reviewBindingSha256 = reviewHash, acceptContainerOnlyBrowserSandbox = true }, Token)).StatusCode);
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url,
            new { scopeSha256 = scopeHash, reviewBindingSha256 = reviewHash }, Token),
            HttpStatusCode.Conflict, "SMOKE_ISOLATION_ACK_REQUIRED");
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url,
            new { scopeSha256 = new string('0', 64), reviewBindingSha256 = reviewHash, acceptContainerOnlyBrowserSandbox = true }, Token),
            HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url,
            new { scopeSha256 = scopeHash, acceptContainerOnlyBrowserSandbox = true }, Token),
            HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
        var request = new
        {
            scopeSha256 = scopeHash,
            reviewBindingSha256 = reviewHash,
            acceptContainerOnlyBrowserSandbox = true,
            executionEnabled = true,
            verified = true,
        };
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url, request, Token),
            HttpStatusCode.ServiceUnavailable, "EXECUTION_UNAVAILABLE");
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url, request, Token),
            HttpStatusCode.ServiceUnavailable, "EXECUTION_UNAVAILABLE");
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.False(await context.Jobs.AnyAsync(j => j.ProjectId == project, Token));
        Assert.Equal(2, await context.InferenceLeases.CountAsync(l => l.ProjectId == project, Token));
        Assert.Equal(1, await context.EngineeringRuns.CountAsync(r => r.ProjectId == project, Token));
        await context.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
            setters => setters.SetProperty(l => l.ResponseSha256, Sha256Hex.Of("new response").Value), Token);
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url, request, Token),
            HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
    }

    [Fact]
    public async Task Unproven_or_nonlatest_source_cannot_receive_smoke_consent()
    {
        var (project, run, _) = await SeedAsync(proven: false);
        using var client = host.CreateAuthenticatedClient();
        var url = $"/api/projects/{project}/engineering-runs/{run}/source-smoke";
        var request = new
        {
            scopeSha256 = new string('a', 64),
            reviewBindingSha256 = new string('b', 64),
            acceptContainerOnlyBrowserSandbox = true,
        };
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url, request, Token),
            HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
        var other = await host.SeedProjectAsync();
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync($"/api/projects/{other.Id}/engineering-runs/{run}/source-smoke", request, Token),
            HttpStatusCode.NotFound, "NOT_FOUND");

        var (validProject, validRun, _) = await SeedAsync();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(validProject, validRun), Token);
        var store = host.Services.GetRequiredService<Application.Engineering.IEngineeringStore>();
        var next = await store.AdmitAsync(validProject, a => Task.FromResult(
            EngineeringRunState.Admit(a.Planning, PlanningScenario.Model, DateTimeOffset.UtcNow.AddMinutes(1))), Token);
        var validRequest = new
        {
            scopeSha256 = Field(scope, "scopeSha256"),
            reviewBindingSha256 = Field(scope, "reviewBindingSha256"),
            acceptContainerOnlyBrowserSandbox = true,
        };
        foreach (var id in new[] { validRun, next.Run.Id })
        {
            await PlanningEndpointTests.Refused(await client.PostAsJsonAsync($"/api/projects/{validProject}/engineering-runs/{id}/source-smoke", validRequest, Token),
                HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
        }
    }
}
