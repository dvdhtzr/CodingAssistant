using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class WorkflowResetTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    // What each scope empties, in stage order. A scope also empties everything listed before it.
    private static readonly (string Scope, string[] Tables)[] ResetStages =
    [
        ("quality", ["collaboration_sessions", "agent_communications", "delegated_repair_authorizations",
            "lineage_repair_authorizations", "repair_rechecks", "repair_proposals", "issue_dispositions", "lead_reviews"]),
        ("engineering", ["engineering_runs", "engineering_messages", "delegation_policies", "work_plan_revisions",
            "source_smoke_receipts"]),
        ("plan", ["implementation_plans", "coordination_grants", "coordination_intents"]),
        ("architecture", ["architecture_decisions"]),
        ("discovery", ["specifications", "interview_messages", "interview_sessions", "agent_role_models", "inference_leases",
            "project_drafts", "html_artifacts", "task_builds", "knowledge_sources", "mcp_capability_grants"]),
        ("all", []),
    ];

    private static readonly string[] ProjectReads =
    [
        "", "/engineering-issues", "/repair-proposals/latest", "/qa-reviews/latest", "/lead-reviews/latest", "/coordination",
        "/draft-build", "/html", "/architecture-readiness", "/architecture-decisions", "/implementation-plan", "/atlas-imports",
        "/engineering-delegation", "/upfront-team-authorization", "/engineering-delegation/history", "/activity",
        "/adaptive-work-plan", "/work-plan", "/agent-models", "/inference-leases", "/delivery-evidence", "/engineering-runs/latest",
        "/engineering-messages", "/agent-communications", "/runs", "/interview", "/handoffs", "/skill-reviews", "/skill-uses",
        "/repair-cycles", "/repair-cycles/latest", "/collaboration/latest",
    ];

    [Theory]
    [InlineData("quality")]
    [InlineData("engineering")]
    [InlineData("plan")]
    [InlineData("architecture")]
    [InlineData("discovery")]
    [InlineData("all")]
    public async Task Reset_empties_exactly_its_stages_and_leaves_every_project_view_readable(string scope)
    {
        var (project, run, _) = await SeedAsync();
        var (other, _, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await RepairAndRecheckAsync(project, run, client);
        var before = await RowsAsync(project);
        var otherBefore = await RowsAsync(other);
        Assert.All(["lead_reviews", "repair_proposals", "repair_rechecks", "engineering_runs", "jobs"], t => Assert.NotEqual(0, before[t]));

        using var response = await ResetAsync(client, project, scope);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var emptied = ResetStages.TakeWhile(s => s.Scope != scope).Append(ResetStages.Single(s => s.Scope == scope))
            .SelectMany(s => s.Tables).ToHashSet(StringComparer.Ordinal);
        var after = await RowsAsync(project);
        Assert.All(after, row => Assert.True(row.Value == (row.Key switch
        {
            "activity_events" => before[row.Key] + 1, // The reset itself is recorded.
            "jobs" => scope == "quality" ? 1 : 0, // A Quality reset keeps the repair that produced the kept source.
            _ => emptied.Contains(row.Key) ? 0 : before[row.Key],
        }), $"{row.Key}: {before[row.Key]} -> {row.Value}"));
        Assert.Equal(otherBefore, await RowsAsync(other));
        await AssertReadableAsync(client, project);
    }

    [Fact]
    public async Task Quality_reset_keeps_the_repaired_source_and_a_new_review_starts_a_fresh_history()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await RepairAndRecheckAsync(project, run, client);
        string latest;
        await using (var context = await ContextAsync())
        {
            latest = (await context.EngineeringRuns.AsNoTracking().Where(r => r.ProjectId == project)
                .OrderByDescending(r => r.CreatedUtc).FirstAsync(Token)).Id;
        }

        Assert.NotEqual(run, latest);
        using (await ResetAsync(client, project, "quality"))
        {
        }

        _ = await LeadWithFindingAsync(project, latest, client,
            RepairLeadArchitectureFinding.Replace("<h1>Notes</h1>", "<h2>Saved notes</h2>", StringComparison.Ordinal));

        var activity = await client.GetStringAsync($"/api/projects/{project}/activity?limit=200", Token);
        Assert.DoesNotContain("RepairRecoveryRefused", activity);
        await AssertReadableAsync(client, project);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Quality_reset_removes_repair_authority_granted_for_the_deleted_reviews(bool lineage)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        _ = lineage
            ? (await PrepareLineageRepairAsync(project, run, client, 2)).Session
            : (await PrepareDelegatedRepairAsync(project, run, client, delegatedTriage: true)).Session;
        var table = lineage ? "lineage_repair_authorizations" : "delegated_repair_authorizations";
        Assert.Equal(1, (await RowsAsync(project))[table]);

        using var response = await ResetAsync(client, project, "quality");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, (await RowsAsync(project))[table]);
        await AssertReadableAsync(client, project);
    }

    [Theory]
    [InlineData("quality", "Interrupted")]
    [InlineData("engineering", null)]
    public async Task Reset_ends_an_approved_source_coordination_grant(string scope, string? expected)
    {
        var (project, _, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var grant = await ApprovedSourceGrantAsync(client, project);

        using var response = await ResetAsync(client, project, scope);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var context = await ContextAsync();
        var saved = await context.CoordinationGrants.AsNoTracking().SingleOrDefaultAsync(g => g.Id == grant, Token);
        Assert.Equal(expected, saved?.State.ToString());
        Assert.Equal(expected is null ? null : CoordinationStopReason.ScopeChanged, saved?.StopReason);
        await AssertReadableAsync(client, project);
    }

    [Fact]
    public async Task Reset_and_delete_are_refused_while_a_job_is_unfinished()
    {
        var (project, _, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var jobs = host.Services.GetRequiredService<JobRunner>();
        var started = host.Blocking.Started.Task;
        var job = await jobs.EnqueueAsync(BlockingJobHandler.Kind, project, new { }, null, Token);
        await started.WaitAsync(TimeSpan.FromSeconds(20), Token);
        try
        {
            var before = await RowsAsync(project);
            using var reset = await ResetAsync(client, project, "all");
            using var delete = await client.DeleteAsync($"/api/projects/{project}", Token);

            Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict), (reset.StatusCode, delete.StatusCode));
            Assert.Equal(before, await RowsAsync(project));
        }
        finally
        {
            host.Blocking.Release();
            await jobs.WaitAsync(job, Token);
        }

        using var retried = await ResetAsync(client, project, "all");
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
    }

    [Fact]
    public async Task Reset_and_delete_wait_for_a_pending_next_step_and_a_restart_shows_it_as_stopped()
    {
        var (project, _, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var now = DateTimeOffset.UtcNow;
        var job = Job.Create("engineering.repair", project, "{}", null, 1, now);
        job.Admit(now);
        job.Start(now);
        job.Succeed(now, hasNextStep: true); // The process stopped before the step could finish.
        await host.Services.GetRequiredService<IJobStore>().AddAsync(job, null, Token);

        using var reset = await ResetAsync(client, project, "all");
        using var delete = await client.DeleteAsync($"/api/projects/{project}", Token);
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict), (reset.StatusCode, delete.StatusCode));

        await host.Services.GetRequiredService<JobRunner>().RecoverAsync(Token);

        var history = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project}/activity?limit=200", Token);
        var shown = Assert.Single(history.GetProperty("events").EnumerateArray(),
            e => e.GetProperty("kind").GetString() == "JobNextStepStopped");
        Assert.Contains("will not start again by itself", shown.GetRawText(), StringComparison.Ordinal);
        using var retried = await ResetAsync(client, project, "all");
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
    }

    [Fact]
    public async Task Reset_is_refused_while_a_model_call_is_in_flight()
    {
        var (project, _, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await using (var context = await ContextAsync())
        {
            // Planning calls the model without a job, so the lease is the only sign of it.
            context.InferenceLeases.Add(InferenceLease.Start(project, AgentRole.TechnicalLead, "plan:" + project.Value,
                Sha256Hex.Of("source").Value, PlanningScenario.Model, DateTimeOffset.UtcNow));
            await context.SaveChangesAsync(Token);
        }

        using var response = await ResetAsync(client, project, "plan");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(1, (await RowsAsync(project))["implementation_plans"]);
    }

    [Fact]
    public async Task Repeating_a_reset_request_deletes_nothing_new_and_another_scope_conflicts()
    {
        var (project, _, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var request = HexId.New();
        using var first = await ResetAsync(client, project, "quality", request);
        using var repeated = await ResetAsync(client, project, "quality", request);
        using var different = await ResetAsync(client, project, "all", request);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Conflict),
            (first.StatusCode, repeated.StatusCode, different.StatusCode));
        Assert.Equal(1, (await RowsAsync(project))["engineering_runs"]);
    }

    /// <summary>A Lead finding that is repaired by a child run and rechecked as addressed.</summary>
    private async Task RepairAndRecheckAsync(ProjectId project, string run, HttpClient client)
    {
        await LeadWithFindingAsync(project, run, client, RepairLeadArchitectureFinding);
        var classified = await ClassifiedProposalAsync(project, run, client);
        var (engineer, lead) = (host.Chat.EngineerReply, host.Chat.LeadReply);
        try
        {
            host.Chat.EngineerReply = ExcerptRemovedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycle = admitted.GetProperty("id").GetString()!;
            var repaired = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycle), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(JobState.Succeeded, repaired.State);
            host.Chat.LeadReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
            await RecheckToCompletionAsync(project, cycle, client);
        }
        finally
        {
            (host.Chat.EngineerReply, host.Chat.LeadReply) = (engineer, lead);
        }
    }

    private static Task<HttpResponseMessage> ResetAsync(HttpClient client, ProjectId project, string scope, string? requestId = null) =>
        client.PostAsJsonAsync($"/api/projects/{project}/workflow-reset", new
        {
            requestId = requestId ?? HexId.New(),
            scope,
            confirmation = $"RESET {scope.ToUpperInvariant()} {project}",
        }, Token);

    private static async Task<string> ApprovedSourceGrantAsync(HttpClient client, ProjectId project)
    {
        var url = $"/api/projects/{project}/coordination";
        using var previewed = await client.PostAsJsonAsync(url + "/preview", new { phase = "SourceAndReview", durationMinutes = 60 }, Token);
        previewed.EnsureSuccessStatusCode();
        var preview = await previewed.Content.ReadFromJsonAsync<JsonElement>(Token);
        var grantId = preview.GetProperty("grantId").GetString()!;
        var bindingSha256 = preview.GetProperty("bindingSha256").GetString();
        using var approved = await client.PostAsJsonAsync(url + "/approve", new
        {
            phase = "SourceAndReview",
            grantId,
            revision = preview.GetProperty("revision").GetInt32(),
            bindingSha256,
            confirmation = "APPROVE COORDINATION " + bindingSha256,
        }, Token);
        approved.EnsureSuccessStatusCode();
        return grantId;
    }

    /// <summary>Every project view answers as it does for a project that never reached the reset stage.</summary>
    private async Task AssertReadableAsync(HttpClient client, ProjectId project)
    {
        var fresh = (await host.SeedProjectAsync()).Id;
        foreach (var path in ProjectReads)
        {
            using var response = await client.GetAsync($"/api/projects/{project}{path}", Token);
            if (!response.IsSuccessStatusCode)
            {
                using var expected = await client.GetAsync($"/api/projects/{fresh}{path}", Token);
                Assert.True(expected.StatusCode == response.StatusCode,
                    $"{path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Token)}");
            }
        }
    }

    private Task<AppDbContext> ContextAsync() =>
        host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);

    /// <summary>Row counts of every table that has a project_id column, read from the real schema so new tables are covered.</summary>
    private async Task<Dictionary<string, long>> RowsAsync(ProjectId project)
    {
        await using var context = await ContextAsync();
        await context.Database.OpenConnectionAsync(Token);
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = """
            SELECT m.name FROM sqlite_master m JOIN pragma_table_info(m.name) c
            WHERE m.type = 'table' AND c.name = 'project_id' ORDER BY m.name
            """;
        var tables = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(Token))
        {
            while (await reader.ReadAsync(Token))
            {
                tables.Add(reader.GetString(0));
            }
        }

        var id = command.CreateParameter();
        (id.ParameterName, id.Value) = ("$project", project.Value);
        command.Parameters.Add(id);
        var rows = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            command.CommandText = "SELECT count(*) FROM \"" + table + "\" WHERE project_id = $project";
            rows[table] = (long)(await command.ExecuteScalarAsync(Token))!;
        }

        return rows;
    }
}
