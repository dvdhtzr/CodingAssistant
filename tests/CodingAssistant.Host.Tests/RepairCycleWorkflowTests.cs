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
        var gate = new ScriptedChat.ReplyGate();
        string cycleId;
        string childRun;
        try
        {
            host.Chat.EngineerReply = ScopedRepairReply;
            host.Chat.EngineerGate = gate;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            cycleId = admitted.GetProperty("id").GetString()!;
            childRun = admitted.GetProperty("runId").GetString()!;
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(run, admitted.GetProperty("parentRunId").GetString());
            Assert.False(admitted.GetProperty("verified").GetBoolean());
            Assert.True(admitted.GetProperty("sourceWriteAuthorized").GetBoolean());
            Assert.False(admitted.GetProperty("executionEnabled").GetBoolean());
            Assert.Equal("Open", admitted.GetProperty("findingsState").GetString());

            var active = await client.GetFromJsonAsync<JsonElement>(RepairUrl(project) + "/" + cycleId, Token);
            Assert.Equal("Running", active.GetProperty("jobState").GetString());
            Assert.Equal("Running", active.GetProperty("runStatus").GetString());
            Assert.True(active.GetProperty("sourceWriteAuthorized").GetBoolean());

            gate.Release.TrySetResult();
            var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(JobState.Succeeded, finished.State);
        }
        finally
        {
            host.Chat.EngineerGate = null;
            gate.Release.TrySetResult();
            host.Chat.EngineerReply = originalReply;
        }

        var cycle = (await client.GetFromJsonAsync<JsonElement>(RepairUrl(project) + "/" + cycleId, Token));
        Assert.Equal("Generated", cycle.GetProperty("runStatus").GetString());
        Assert.Equal("RepairSourceGenerated", cycle.GetProperty("phase").GetString());
        Assert.True(cycle.GetProperty("current").GetBoolean());
        Assert.False(cycle.GetProperty("verified").GetBoolean());
        Assert.False(cycle.GetProperty("sourceWriteAuthorized").GetBoolean());
        Assert.False(cycle.GetProperty("executionEnabled").GetBoolean());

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

            var history = await client.GetFromJsonAsync<JsonElement>(RecoveryUrl(project, classified.Id), Token);
            AssertStoppedRecovery(history, "RepairCycleUnsuccessful", "Failed");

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

    [Fact]
    public async Task Owner_cancel_before_a_late_repair_reply_refuses_the_save_and_leaves_parent_and_child_unchanged()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var before = await ReadSourceAsync(project, run);
        var classified = await ClassifiedProposalAsync(project, run, client);
        var gate = new ScriptedChat.ReplyGate();
        host.Chat.EngineerGate = gate;
        var callsBefore = host.Chat.EngineerCalls;
        try
        {
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            var childRun = admitted.GetProperty("runId").GetString()!;
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);

            // The owner stops the cycle while the model is still answering.
            (await client.PostAsync(RepairUrl(project) + "/" + cycleId + "/cancel", null, Token)).EnsureSuccessStatusCode();
            var afterCancel = await client.GetFromJsonAsync<JsonElement>(RepairUrl(project) + "/" + cycleId, Token);
            Assert.Equal("RepairInterrupted", afterCancel.GetProperty("phase").GetString());
            Assert.False(afterCancel.GetProperty("sourceWriteAuthorized").GetBoolean());

            // The late reply arrives after the stop. It must not save, and it must not be replayed.
            gate.Release.TrySetResult();
            var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(JobState.Cancelled, finished.State);
            Assert.Equal(callsBefore + 1, host.Chat.EngineerCalls);

            var history = await client.GetFromJsonAsync<JsonElement>(RecoveryUrl(project, classified.Id), Token);
            AssertStoppedRecovery(history, "RepairCycleUnsuccessful", "Cancelled");

            var cycle = await client.GetFromJsonAsync<JsonElement>(RepairUrl(project) + "/" + cycleId, Token);
            Assert.NotEqual("Generated", cycle.GetProperty("runStatus").GetString());
            var child = await ReadSourceAsync(project, childRun);
            Assert.Null(child.LineageSha256);
            Assert.Equal(before.State.SourceFingerprint(), child.State.SourceFingerprint());
            Assert.False(child.State.HasReviewableSource);

            await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
            Assert.Equal(0, await context.EngineeringSourceWrites.CountAsync(w => w.RunId == childRun, Token));
        }
        finally
        {
            host.Chat.EngineerGate = null;
            gate.Release.TrySetResult();
        }

        var parent = await ReadSourceAsync(project, run);
        Assert.Equal(before.State.SourceFingerprint(), parent.State.SourceFingerprint());
    }

    [Fact]
    public async Task Restart_interrupts_an_inflight_repair_and_a_late_reply_neither_replays_inference_nor_saves_source()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var before = await ReadSourceAsync(project, run);
        var classified = await ClassifiedProposalAsync(project, run, client);
        var gate = new ScriptedChat.ReplyGate();
        host.Chat.EngineerGate = gate;
        var callsBefore = host.Chat.EngineerCalls;
        try
        {
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            var childRun = admitted.GetProperty("runId").GetString()!;
            var jobId = JobId.Parse(cycleId);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(callsBefore + 1, host.Chat.EngineerCalls);

            // Startup recovery, in the same order the host runs it.
            await host.Services.GetRequiredService<JobRunner>().RecoverAsync(Token);
            await host.Services.GetRequiredService<EngineeringService>().RecoverAsync(Token);
            await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
            {
                Assert.Equal(JobState.Interrupted, (await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId, Token)).State);
            }

            // The answer that was in flight before the restart arrives now. It must be refused.
            gate.Release.TrySetResult();
            await WaitForCycleStoppedAsync(client, project, cycleId);

            // No replay: the interrupted call was the only model call for this repair.
            Assert.Equal(callsBefore + 1, host.Chat.EngineerCalls);
            var cycle = await client.GetFromJsonAsync<JsonElement>(RepairUrl(project) + "/" + cycleId, Token);
            Assert.NotEqual("Generated", cycle.GetProperty("runStatus").GetString());
            Assert.NotEqual(JobState.Succeeded.ToString(), cycle.GetProperty("jobState").GetString());
            var history = await client.GetFromJsonAsync<JsonElement>(RecoveryUrl(project, classified.Id), Token);
            AssertStoppedRecovery(history, "RepairCycleUnsuccessful", "Interrupted");
            var child = await ReadSourceAsync(project, childRun);
            Assert.Null(child.LineageSha256);
            Assert.Equal(before.State.SourceFingerprint(), child.State.SourceFingerprint());

            await using var writes = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
            Assert.Equal(0, await writes.EngineeringSourceWrites.CountAsync(w => w.RunId == childRun, Token));
        }
        finally
        {
            host.Chat.EngineerGate = null;
            gate.Release.TrySetResult();
        }
    }

    [Fact]
    public async Task Repair_cycle_from_one_project_is_refused_by_another_project_and_leaves_the_owning_cycle_unchanged()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var classified = await ClassifiedProposalAsync(project, run, client);
        var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
        var cycleId = admitted.GetProperty("id").GetString()!;
        await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

        var (other, _, _) = await SeedAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(RepairUrl(other) + "/" + cycleId, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(RepairUrl(other) + "/" + cycleId + "/cancel", null, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(RepairUrl(other),
            RepairRequest(classified, "index.html"), Token)).StatusCode);

        var latest = await client.GetFromJsonAsync<JsonElement>(RepairUrl(other) + "/latest", Token);
        Assert.Equal(JsonValueKind.Null, latest.GetProperty("cycle").ValueKind);

        var owned = await client.GetFromJsonAsync<JsonElement>(RepairUrl(project) + "/" + cycleId, Token);
        Assert.Equal("Generated", owned.GetProperty("runStatus").GetString());
        Assert.Equal("Succeeded", owned.GetProperty("jobState").GetString());

        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Equal(0, await context.Jobs.CountAsync(j => j.Kind == "engineering.repair" && j.ProjectId == other, Token));
    }

    [Fact]
    public async Task Tampered_repair_binding_fails_the_save_and_leaves_source_unchanged()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var before = await ReadSourceAsync(project, run);
        var classified = await ClassifiedProposalAsync(project, run, client);
        var gate = new ScriptedChat.ReplyGate();
        host.Chat.EngineerGate = gate;
        try
        {
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            var childRun = admitted.GetProperty("runId").GetString()!;
            var jobId = JobId.Parse(cycleId);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);

            // Widen the stored authorization while the job is in flight; the recorded binding no longer matches it.
            var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using (var context = await factory.CreateDbContextAsync(Token))
            {
                var stored = (await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId, Token)).PayloadJson;
                var tampered = stored.Replace("index.html", "app.js", StringComparison.Ordinal);
                Assert.NotEqual(stored, tampered);
                await context.Jobs.Where(j => j.Id == jobId)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.PayloadJson, tampered), Token);
            }

            gate.Release.TrySetResult();
            var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(jobId, Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(JobState.Failed, finished.State);

            var cycle = await client.GetFromJsonAsync<JsonElement>(RepairUrl(project) + "/" + cycleId, Token);
            Assert.Equal("Failed", cycle.GetProperty("runStatus").GetString());
            Assert.Equal("SOURCE_CHANGED", cycle.GetProperty("errorCode").GetString());
            var child = await ReadSourceAsync(project, childRun);
            Assert.Null(child.LineageSha256);
            Assert.Equal(before.State.SourceFingerprint(), child.State.SourceFingerprint());

            await using var writes = await factory.CreateDbContextAsync(Token);
            Assert.Equal(0, await writes.EngineeringSourceWrites.CountAsync(w => w.RunId == childRun, Token));
        }
        finally
        {
            host.Chat.EngineerGate = null;
            gate.Release.TrySetResult();
        }
    }

    private static async Task WaitForCycleStoppedAsync(HttpClient client, ProjectId project, string cycleId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (true)
        {
            var cycle = await client.GetFromJsonAsync<JsonElement>(RepairUrl(project) + "/" + cycleId, Token);
            if (cycle.GetProperty("runStatus").GetString() != "Running")
            {
                return;
            }

            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException("The repair cycle did not stop after its reply was released.");
            }

            await Task.Delay(50, Token);
        }
    }

    // Proposed recheck contract (not yet implemented): the Lead or QA role rechecks the original findings against the
    // repaired child source. A model verdict never closes a finding; the deterministic evidence gate runs first.
    private const string RecheckAddressedReply = """
        {"verdicts":[{"reviewId":"{REVIEW}","findingIndex":0,"verdict":"Addressed","rationale":"The listing logic now renders saved notes."}]}
        """;

    private const string ExcerptRemovedRepairReply = """
        {"summary":"Replaces the cited heading.","files":[{"path":"index.html","purpose":"Browser entry point",
         "content":"<!doctype html><html><body><h2>Saved notes</h2><p>Repaired listing</p></body></html>"}],
         "verificationNotes":["Open the page and confirm the listing."]}
        """;

    private async Task<JsonElement> RecheckToCompletionAsync(ProjectId project, string cycleId, HttpClient client)
    {
        var started = await client.PostAsJsonAsync(RecheckUrl(project, cycleId), new { ownerAuthorized = true }, Token);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var recheckId = (await started.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("id").GetString()!;
        await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(recheckId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
        return await client.GetFromJsonAsync<JsonElement>(RecheckUrl(project, cycleId) + "/" + recheckId, Token);
    }

    private static string RecheckUrl(ProjectId project, string cycleId) => RepairUrl(project) + "/" + cycleId + "/recheck";

    [Fact]
    public async Task Recheck_refuses_without_owner_authorization_and_for_a_failed_repair()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var classified = await ClassifiedProposalAsync(project, run, client);

        var original = host.Chat.EngineerReply;
        try
        {
            host.Chat.EngineerReply = OutOfScopeRepairReply;
            var failed = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var failedId = failed.GetProperty("id").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(failedId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(RecheckUrl(project, failedId),
                new { ownerAuthorized = false }, Token)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(RecheckUrl(project, failedId),
                new { ownerAuthorized = true }, Token)).StatusCode);
        }
        finally
        {
            host.Chat.EngineerReply = original;
        }
    }

    [Fact]
    public async Task Recheck_keeps_a_finding_open_when_its_cited_excerpt_remains_even_if_the_model_says_addressed()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithFindingAsync(project, run, client);
        var classified = await ClassifiedProposalAsync(project, run, client);

        var original = host.Chat.EngineerReply;
        try
        {
            // ScopedRepairReply still contains the cited "<h1>Notes</h1>" excerpt.
            host.Chat.EngineerReply = ScopedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

            var original2 = host.Chat.LeadReply;
            try
            {
                host.Chat.LeadReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
                var body = await RecheckToCompletionAsync(project, cycleId, client);
                var finding = Assert.Single(body.GetProperty("findings").EnumerateArray());
                Assert.Equal("ExcerptPresent", finding.GetProperty("gate").GetString());
                Assert.Equal("NotAddressed", finding.GetProperty("verdict").GetString());
                Assert.Equal("Open", finding.GetProperty("state").GetString());
            }
            finally
            {
                host.Chat.LeadReply = original2;
            }
        }
        finally
        {
            host.Chat.EngineerReply = original;
        }
    }

    [Fact]
    public async Task Lead_finding_is_repaired_rechecked_addressed_and_then_closed_by_the_owner()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithFindingAsync(project, run, client, RepairLeadArchitectureFinding);
        var classified = await ClassifiedProposalAsync(project, run, client);
        var originalEngineer = host.Chat.EngineerReply;
        var originalLead = host.Chat.LeadReply;
        try
        {
            host.Chat.EngineerReply = ExcerptRemovedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

            host.Chat.LeadReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
            var recheck = await RecheckToCompletionAsync(project, cycleId, client);
            var finding = Assert.Single(recheck.GetProperty("findings").EnumerateArray());
            Assert.Equal("Addressed", finding.GetProperty("verdict").GetString());
            if (host.RoleObservationEnabled)
            {
                var proof = finding.GetProperty("observation");
                var leaseId = proof.GetProperty("leaseId").GetString();
                var path = $"/api/projects/{project.Value}/observatory/ordinary-rechecks/{recheck.GetProperty("id").GetString()}/{leaseId}";
                var receipt = await client.GetFromJsonAsync<JsonElement>(path, Token);
                Assert.Equal(leaseId, receipt.GetProperty("leaseId").GetString());
                Assert.Equal("Addressed", Assert.Single(receipt.GetProperty("findings").EnumerateArray()).GetProperty("verdict").GetString());
                Assert.Equal(proof.GetProperty("responseSha256").GetString(), receipt.GetProperty("responseSha256").GetString());
                using var denied = await client.GetAsync($"/api/projects/{ProjectId.New().Value}/observatory/ordinary-rechecks/{recheck.GetProperty("id").GetString()}/{leaseId}", Token);
                Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            }
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadReply = originalLead;
        }

        // The recheck alone closes nothing. The owner closes the finding through the disposition ledger.
        var issue = ArchitectureIssue(await IssuesPageAsync(project, run, client));
        using var response = await client.PostAsJsonAsync(DispositionUrl(project, issue.Id),
            DispositionBody(rationale: "Repaired and rechecked as addressed by the Lead."), Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = await client.GetFromJsonAsync<EngineeringIssuePage>(IssueUrl(project, run), Token);
        Assert.Equal("Dispositioned", ArchitectureIssue(after!).State);
    }

    private static EngineeringIssue ArchitectureIssue(EngineeringIssuePage page) =>
        page.Issues.Single(i => i.Issue.Finding.Origin == "LeadSoftwareEngineer" && i.Issue.Finding.Category == "Architecture").Issue;

    private static EngineeringIssue CorrectnessIssue(EngineeringIssuePage page) =>
        page.Issues.Single(i => i.Issue.Finding.Origin == "LeadSoftwareEngineer" && i.Issue.Finding.Category == "Correctness").Issue;

    [Fact]
    public async Task Recheck_of_one_finding_never_closes_a_second_finding_on_the_same_path()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithFindingAsync(project, run, client, RepairLeadArchitectureFinding);
        var classified = await ClassifiedProposalAsync(project, run, client);
        var originalEngineer = host.Chat.EngineerReply;
        var originalLead = host.Chat.LeadReply;
        try
        {
            host.Chat.EngineerReply = ExcerptRemovedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

            host.Chat.LeadReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
            _ = await RecheckToCompletionAsync(project, cycleId, client);
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadReply = originalLead;
        }

        // Both findings sit on index.html. The recheck covered only the classified Architecture finding, so the
        // Correctness finding on the same path must stay Open.
        var page = await IssuesPageAsync(project, run, client);
        Assert.Equal("Open", CorrectnessIssue(page).State);
        Assert.Equal("Open", ArchitectureIssue(page).State);
    }

    [Fact]
    public async Task Recheck_addressed_verdict_never_closes_the_finding_without_owner_disposition()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithFindingAsync(project, run, client);
        var classified = await ClassifiedProposalAsync(project, run, client);

        var original = host.Chat.EngineerReply;
        try
        {
            // The repair removes the cited excerpt, so the deterministic gate passes and the model is consulted.
            host.Chat.EngineerReply = ExcerptRemovedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

            var issuesBefore = await client.GetStringAsync(ProjectRoute(project) + "/engineering-issues?runId=" + run, Token);
            var originalLead = host.Chat.LeadReply;
            try
            {
                host.Chat.LeadReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
                var body = await RecheckToCompletionAsync(project, cycleId, client);
                var finding = Assert.Single(body.GetProperty("findings").EnumerateArray());
                Assert.Equal("Passed", finding.GetProperty("gate").GetString());
                Assert.Equal("Addressed", finding.GetProperty("verdict").GetString());
                Assert.Equal("Open", finding.GetProperty("state").GetString());
            }
            finally
            {
                host.Chat.LeadReply = originalLead;
            }

            // The recheck records nothing: the engineering-issues readback is byte-for-byte unchanged.
            var issuesAfter = await client.GetStringAsync(ProjectRoute(project) + "/engineering-issues?runId=" + run, Token);
            Assert.Equal(issuesBefore, issuesAfter);
        }
        finally
        {
            host.Chat.EngineerReply = original;
        }
    }

    // Durable recheck contract (proposed, not yet implemented): admission returns a persisted recheck job; the verdicts
    // survive readback by id and as latest; a second admission for the same cycle replays the same recheck.
    [Fact]
    public async Task Durable_recheck_persists_gated_verdicts_and_reads_back_by_id_and_latest()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var classified = await ClassifiedProposalAsync(project, run, client);
        var original = host.Chat.EngineerReply;
        var originalLead = host.Chat.LeadReply;
        try
        {
            host.Chat.EngineerReply = ExcerptRemovedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

            host.Chat.LeadReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
            var started = await client.PostAsJsonAsync(RecheckUrl(project, cycleId), new { ownerAuthorized = true }, Token);
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);
            var recheck = await started.Content.ReadFromJsonAsync<JsonElement>(Token);
            var recheckId = recheck.GetProperty("id").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(recheckId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

            var byId = await client.GetFromJsonAsync<JsonElement>(RecheckUrl(project, cycleId) + "/" + recheckId, Token);
            Assert.Equal("Succeeded", byId.GetProperty("state").GetString());
            Assert.Equal(cycleId, byId.GetProperty("cycleId").GetString());
            Assert.Equal(recheckId, byId.GetProperty("id").GetString());
            using var wrongCycle = await client.GetAsync(RecheckUrl(project, JobId.New().Value) + "/" + recheckId, Token);
            Assert.Equal(HttpStatusCode.NotFound, wrongCycle.StatusCode);
            using var wrongProject = await client.GetAsync(RecheckUrl(ProjectId.New(), cycleId) + "/" + recheckId, Token);
            Assert.Equal(HttpStatusCode.NotFound, wrongProject.StatusCode);
            using var wrongRecheck = await client.GetAsync(RecheckUrl(project, cycleId) + "/" + JobId.New().Value, Token);
            Assert.Equal(HttpStatusCode.NotFound, wrongRecheck.StatusCode);
            var finding = Assert.Single(byId.GetProperty("findings").EnumerateArray());
            Assert.Equal("Passed", finding.GetProperty("gate").GetString());
            Assert.Equal("Addressed", finding.GetProperty("verdict").GetString());
            Assert.Equal("Open", finding.GetProperty("state").GetString());

            var latest = await client.GetFromJsonAsync<JsonElement>(RecheckUrl(project, cycleId) + "/latest", Token);
            Assert.Equal(recheckId, latest.GetProperty("id").GetString());

            // An exact re-admission replays the same durable recheck rather than starting another model call.
            var replay = await client.PostAsJsonAsync(RecheckUrl(project, cycleId), new { ownerAuthorized = true }, Token);
            Assert.Equal(recheckId, (await replay.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("id").GetString());
        }
        finally
        {
            host.Chat.EngineerReply = original;
            host.Chat.LeadReply = originalLead;
        }
    }

    private static string ProjectRoute(ProjectId project) => $"/api/projects/{project}";

    private static string ReferenceFromChild(string childRun, string proposalId) =>
        "engineering:" + childRun + ":repair:" + proposalId;
}
