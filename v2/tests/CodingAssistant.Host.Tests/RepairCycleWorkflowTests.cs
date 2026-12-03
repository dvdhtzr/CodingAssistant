using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string RepairedIndex = "<!doctype html><html><body><h1>Notes</h1><p>Repaired listing</p></body></html>";

    private const string ScopedRepairReply = """
        {"summary":"Repairs the notes listing entry point.","files":[{"path":"index.html","purpose":"Browser entry point",
         "content":"<!doctype html><html><body><h1>Notes</h1><p>Repaired listing</p></body></html>"}],
         "verificationNotes":["Open the page and confirm the listing."]}
        """;

    private const string OutOfScopeRepairReply = """
        {"summary":"Repairs the entry point and adds an unrequested script.","files":[
         {"path":"index.html","purpose":"Browser entry point","content":"<!doctype html><html><body><h1>Notes</h1><p>Repaired</p></body></html>"},
         {"path":"app.js","purpose":"Interactive application logic","content":"console.log('unrequested');"}],
         "verificationNotes":["Open the page."]}
        """;

    private static string RepairUrl(ProjectId project) => $"/api/projects/{project}/repair-cycles";

    private static object RepairRequest(RepairProposalView proposal, params string[] paths) =>
        new { proposalId = proposal.Id, proposalSha256 = proposal.ProposalSha256, paths, ownerAuthorized = true };

    private async Task<RepairProposalView> ClassifiedProposalAsync(ProjectId project, string run, HttpClient client)
    {
        var lead = await LeadWithFindingAsync(project, run, client);
        var proposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, lead.Id));
        var classified = await client.PostAsJsonAsync(ProposalUrl(project) + "/" + proposal.Id + "/triage",
            ClassifyRequest(proposal), Token);
        classified.EnsureSuccessStatusCode();
        return (await classified.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;
    }

    private async Task<JsonElement> AdmitRepairAsync(ProjectId project, HttpClient client, object request)
    {
        using var response = await client.PostAsJsonAsync(RepairUrl(project), request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Token));
    }

    [Fact]
    public async Task Repair_cycle_admission_refuses_without_owner_authorization_unclassified_findings_or_out_of_scope_paths()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var lead = await LeadWithFindingAsync(project, run, client);
        var unclassified = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, lead.Id));

        // Unclassified findings grant no write authority.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(RepairUrl(project),
            RepairRequest(unclassified, "index.html"), Token)).StatusCode);

        var proposal = (await client.PostAsJsonAsync(ProposalUrl(project) + "/" + unclassified.Id + "/triage",
            ClassifyRequest(unclassified), Token)).EnsureSuccessStatusCode();
        var classified = (await proposal.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;

        // Owner authorization must be explicit.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(RepairUrl(project),
            new { proposalId = classified.Id, proposalSha256 = classified.ProposalSha256, paths = new[] { "index.html" }, ownerAuthorized = false },
            Token)).StatusCode);

        // A candidate path is advisory: only paths inside the classified scope may be authorized.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(RepairUrl(project),
            RepairRequest(classified, "app.js"), Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(RepairUrl(project),
            RepairRequest(classified), Token)).StatusCode);

        // A proposal hash that does not name the exact reviewed snapshot is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(RepairUrl(project),
            new
            {
                proposalId = classified.Id,
                proposalSha256 = Sha256Hex.Of("not the reviewed snapshot").Value,
                paths = new[] { "index.html" },
                ownerAuthorized = true
            }, Token)).StatusCode);

        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Equal(0, await context.Jobs.CountAsync(j => j.Kind == "engineering.repair" && j.ProjectId == project, Token));
        Assert.Equal(1, await context.EngineeringRuns.CountAsync(r => r.ProjectId == project, Token));
    }

    [Fact]
    public async Task Owner_authorized_repair_generates_exact_scoped_source_from_parent_and_keeps_parent_immutable()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var before = await ReadSourceAsync(project, run);
        var classified = await ClassifiedProposalAsync(project, run, client);

        var originalReply = host.Chat.EngineerReply;
        host.Chat.EngineerReply = ScopedRepairReply;
        var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
        var cycleId = admitted.GetProperty("id").GetString()!;
        var childRun = admitted.GetProperty("runId").GetString()!;
        Assert.Equal(run, admitted.GetProperty("parentRunId").GetString());
        Assert.False(admitted.GetProperty("verified").GetBoolean());
        Assert.True(admitted.GetProperty("sourceWriteAuthorized").GetBoolean());
        Assert.False(admitted.GetProperty("executionEnabled").GetBoolean());
        Assert.Equal("Open", admitted.GetProperty("findingsState").GetString());

        var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token)
            .WaitAsync(TimeSpan.FromSeconds(20), Token);
        host.Chat.EngineerReply = originalReply;
        Assert.Equal(JobState.Succeeded, finished.State);

        var cycle = (await client.GetFromJsonAsync<JsonElement>(RepairUrl(project) + "/" + cycleId, Token));
        Assert.Equal("Generated", cycle.GetProperty("runStatus").GetString());
        Assert.Equal("RepairSourceGenerated", cycle.GetProperty("phase").GetString());
        Assert.True(cycle.GetProperty("current").GetBoolean());
        Assert.False(cycle.GetProperty("verified").GetBoolean());

        var child = await ReadSourceAsync(project, childRun);
        // Saved source is normalized to end with a newline by SourceRules, exactly as ordinary generation saves it.
        Assert.Equal(RepairedIndex + "\n", Assert.Single(child.State.Sources).Content);
        Assert.Equal("Browser entry point", Assert.Single(child.State.Sources).Purpose);
        Assert.NotNull(child.LineageSha256);
        Assert.True(child.LatestSource);

        // The parent and its files are unchanged.
        var parent = await ReadSourceAsync(project, run);
        Assert.Equal(before.State.SourceFingerprint(), parent.State.SourceFingerprint());
        Assert.Equal(before.LineageSha256, parent.LineageSha256);
        Assert.False(parent.LatestSource);

        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var inheritance = await context.EngineeringSourceInheritance.SingleAsync(i => i.RunId == childRun, Token);
        Assert.Equal(run, inheritance.ParentRunId);
        Assert.Equal(SourceInheritanceKind.Repair, inheritance.Kind);
        var write = await context.EngineeringSourceWrites.SingleAsync(w => w.RunId == childRun, Token);
        Assert.NotNull(write.LeaseId);
        var lease = await context.InferenceLeases.SingleAsync(l => l.Id == write.LeaseId, Token);
        Assert.Equal(ReferenceFromChild(childRun, classified.Id), lease.ReferenceId);
        Assert.Equal(child.State.SourceFingerprint(), write.AfterSourceSha256);
        Assert.Equal(1, await context.Jobs.CountAsync(j => j.Kind == "engineering.repair" && j.ProjectId == project, Token));
    }

    [Fact]
    public async Task Repair_output_outside_authorized_scope_fails_safely_without_saving_source_or_becoming_reviewable()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var before = await ReadSourceAsync(project, run);
        var classified = await ClassifiedProposalAsync(project, run, client);

        var original = host.Chat.EngineerReply;
        try
        {
            host.Chat.EngineerReply = OutOfScopeRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            var childRun = admitted.GetProperty("runId").GetString()!;
            var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(JobState.Failed, finished.State);

            var cycle = await client.GetFromJsonAsync<JsonElement>(RepairUrl(project) + "/" + cycleId, Token);
            Assert.Equal("Failed", cycle.GetProperty("runStatus").GetString());
            Assert.Equal("RepairFailed", cycle.GetProperty("phase").GetString());

            // Unchanged inherited source is never a successful repair or reviewable revision.
            var child = await ReadSourceAsync(project, childRun);
            Assert.Null(child.LineageSha256);
            Assert.Equal(before.State.SourceFingerprint(), child.State.SourceFingerprint());
            Assert.False(child.State.HasReviewableSource);
        }
        finally
        {
            host.Chat.EngineerReply = original;
        }

        var parent = await ReadSourceAsync(project, run);
        Assert.Equal(before.State.SourceFingerprint(), parent.State.SourceFingerprint());
    }

    [Fact]
    public async Task Repair_admission_replays_exactly_and_refuses_stale_parent_or_duplicate_active_work()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var classified = await ClassifiedProposalAsync(project, run, client);

        var first = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
        var cycleId = first.GetProperty("id").GetString()!;
        await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

        // Exact replay returns the same cycle; it creates no second run or job.
        var replay = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
        Assert.Equal(cycleId, replay.GetProperty("id").GetString());

        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            Assert.Equal(1, await context.Jobs.CountAsync(j => j.Kind == "engineering.repair" && j.ProjectId == project, Token));
            Assert.Equal(2, await context.EngineeringRuns.CountAsync(r => r.ProjectId == project, Token));
        }

        // Once a newer run supersedes the parent, the same proposal can no longer authorize a write.
        var store = host.Services.GetRequiredService<IEngineeringStore>();
        var newer = await store.AdmitAsync(project, admission => Task.FromResult(
            EngineeringRunState.Admit(admission.Planning, "qwen2.5-coder:14b", DateTimeOffset.UtcNow)), Token);
        var refused = await client.PostAsJsonAsync(RepairUrl(project), RepairRequest(classified, "index.html"), Token);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        await store.UpdateAsync(project, newer.Run.Id, (state, _) =>
        {
            state.Interrupt(false, DateTimeOffset.UtcNow);
            return (true, (AtlasLedgerEntry?)null);
        }, Token);
    }

    private static string ReferenceFromChild(string childRun, string proposalId) =>
        "engineering:" + childRun + ":repair:" + proposalId;
}
