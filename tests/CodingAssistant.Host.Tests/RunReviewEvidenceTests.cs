using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class RunReviewEvidenceTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    [Fact]
    public async Task Completed_ordinary_repair_can_start_exact_new_coordination_but_never_replays_inference()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await ApproveCollaborationPolicyAsync(client, project, run, repair: true);
        var classified = await ClassifiedProposalAsync(project, run, client);
        var original = host.Chat.EngineerReply;
        try
        {
            host.Chat.EngineerReply = ScopedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = Field(admitted, "id");
            var childRun = Field(admitted, "runId");
            var done = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token)
                .WaitAsync(TestLimits.Stuck, Token);
            Assert.Equal(JobState.Succeeded, done.State);
            var calls = host.Chat.EngineerCalls;
            var preview = await PreviewCollaborationAsync(client, project, childRun);
            var request = new StartCollaborationRequest(HexId.New(), childRun, preview.BindingSha256, "START " + preview.BindingSha256);
            var url = RepairUrl(project) + "/" + cycleId + "/resume-collaboration";
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, request with { RunId = run }, Token)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, request with { Confirmation = "START incorrect" }, Token)).StatusCode);
            var response = await client.PostAsJsonAsync(url, request, Token);
            response.EnsureSuccessStatusCode();
            var session = (await response.Content.ReadFromJsonAsync<CollaborationView>(Token))!;
            Assert.Equal(childRun, session.Binding.RunId);
            Assert.True(session.Current);
            Assert.False(session.RepairAuthorized);
            Assert.False(session.ExecutionEnabled);
            var replay = await client.PostAsJsonAsync(url, request, Token);
            replay.EnsureSuccessStatusCode();
            Assert.Equal(session, await replay.Content.ReadFromJsonAsync<CollaborationView>(Token));
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, request with { RequestId = HexId.New() }, Token)).StatusCode);
            Assert.Equal(calls, host.Chat.EngineerCalls);
            var other = await host.SeedProjectAsync();
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(
                RepairUrl(other.Id) + "/" + cycleId + "/resume-collaboration", request, Token)).StatusCode);
        }
        finally
        {
            host.Chat.EngineerReply = original;
        }
    }

    [Fact]
    public async Task Atlas_review_overlay_and_repair_progress_are_exact_run_owner_readbacks_not_authority()
    {
        var (project, run, lease) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var review = await LeadWithFindingAsync(project, run, client);
        var root = $"/api/projects/{project}/engineering-runs/{run}";
        var atlas = await client.GetFromJsonAsync<JsonElement>(root + "/atlas/evidence", Token);
        Assert.Equal(run, Field(atlas, "runId"));
        Assert.Equal(run, Field(atlas.GetProperty("graph"), "runId"));
        Assert.True(atlas.GetProperty("currentSource").GetBoolean());
        Assert.Equal("NOT_TESTED", Field(atlas, "verificationStatus"));
        Assert.False(atlas.GetProperty("verified").GetBoolean());
        var issue = Assert.Single(atlas.GetProperty("issues").GetProperty("issues").EnumerateArray()).GetProperty("issue");
        Assert.Equal("index.html", Field(issue.GetProperty("finding"), "path"));
        Assert.Equal(review.Id, Field(Assert.Single(issue.GetProperty("references").EnumerateArray()), "reviewId"));
        Assert.Contains(atlas.GetProperty("graph").GetProperty("nodes").EnumerateArray(),
            node => Field(node, "kind") == "File" && Field(node, "path") == "index.html");
        var progress = await client.GetFromJsonAsync<JsonElement>(root + "/repair-progress", Token);
        Assert.Empty(progress.GetProperty("attempts").EnumerateArray());
        Assert.False(progress.GetProperty("sourceWriteAuthorized").GetBoolean());

        using var anonymous = host.CreateClient();
        var other = await host.SeedProjectAsync();
        foreach (var suffix in new[] { "/atlas/evidence", "/repair-progress" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(root + suffix, Token)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(
                $"/api/projects/{other.Id}/engineering-runs/{run}" + suffix, Token)).StatusCode);
        }

        var authorizationUrl = $"/api/projects/{project}/upfront-team-authorization";
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(authorizationUrl, Token)).StatusCode);
        var team = await client.GetFromJsonAsync<JsonElement>(authorizationUrl, Token);
        var authorization = team.GetProperty("authorization");
        Assert.Empty(authorization.GetProperty("authorizations").EnumerateArray());
        Assert.False(authorization.GetProperty("combinedPlanAndRepairApproval").GetBoolean());
        Assert.False(authorization.GetProperty("sourceWriteAuthorized").GetBoolean());

        await using (var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await db.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ModelDigest, (string?)null), Token);
        }

        var damaged = await client.GetFromJsonAsync<JsonElement>(root + "/atlas/evidence", Token);
        Assert.False(damaged.GetProperty("currentSource").GetBoolean());
        Assert.Equal(JsonValueKind.Null, damaged.GetProperty("lineageSha256").ValueKind);
        Assert.False(damaged.GetProperty("verified").GetBoolean());
    }
}
