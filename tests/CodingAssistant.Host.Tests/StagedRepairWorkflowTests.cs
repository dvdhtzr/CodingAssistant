using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class StagedRepairWorkflowTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    private const string StagedHtmlReply = """
        {"summary":"Repairs the saved notes entry point.","files":[{"path":"index.html","purpose":"Browser entry point",
         "content":"<!doctype html><html><body><h2>Saved notes</h2><script src=\"app.js\" defer></script></body></html>"}],"verificationNotes":[]}
        """;

    private const string StagedJsReply = """
        {"summary":"Repairs saved notes script.","files":[{"path":"app.js","purpose":"Interactive application logic",
         "content":"const notes = []; function addNote(text) { notes.push(text); }"}],"verificationNotes":[]}
        """;

    private const string StagedJsFinding = """
        {"disposition":"ChangesRequested","summary":"The script has an incomplete notes implementation.",
         "findings":[{"severity":"Major","category":"Correctness","path":"app.js","line":1,
         "evidence":"let old = 1;","impact":"Notes are not stored.","resolution":"Implement notes storage.",
         "verification":"Check the saved notes list."}]}
        """;

    [Theory]
    [InlineData("success")]
    [InlineData("reject")]
    [InlineData("rollback")]
    [InlineData("cancel")]
    [InlineData("restart")]
    [InlineData("successor")]
    [InlineData("successor-reject")]
    public async Task Staged_repair_keeps_first_stage_private_and_commits_all_or_none(string control)
    {
        var successor = control.StartsWith("successor", StringComparison.Ordinal);
        var succeeds = control is "success" or "successor";
        var rejected = control is "reject" or "successor-reject";
        var (project, run, _) = await SeedAsync(
            html: "<!doctype html><html><body><h1>Notes</h1><script src=\"app.js\"></script></body></html>",
            extraFiles: [new EngineeringFileChange("app.js", "Script logic", "let old = 1;")]);
        using var client = host.CreateAuthenticatedClient();
        var parent = await ReadSourceAsync(project, run);
        LeadReviewView lead;
        host.Chat.LeadFileReplies["app.js"] = StagedJsFinding;
        try
        {
            lead = await LeadWithFindingAsync(project, run, client);
        }
        finally
        {
            host.Chat.LeadFileReplies.Remove("app.js");
        }

        var proposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, lead.Id));
        Assert.Equal(2, proposal.Snapshot.Findings.Count);
        foreach (var path in new[] { "app.js", "index.html" })
        {
            using var response = await client.PostAsJsonAsync(ProposalUrl(project) + "/" + proposal.Id + "/triage",
                new ClassifyRepairFindingRequest(proposal.ProposalSha256, proposal.Revision, path, 0,
                    "ImplementationDefect", "Repair the exact reviewed source construct."), Token);
            response.EnsureSuccessStatusCode();
            proposal = (await response.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;
        }

        var request = new RepairCycleRequest(proposal.Id, proposal.ProposalSha256, ["app.js", "index.html"], true,
            StagedProtocol: StagedRepairProtocol.Version, TriageSha256: proposal.TriageSha256, TriageRevision: proposal.Revision);
        using var stale = await client.PostAsJsonAsync(RepairUrl(project), request with { TriageRevision = proposal.Revision - 1 }, Token);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var unauthorized = await client.PostAsJsonAsync(RepairUrl(project), request with { OwnerAuthorized = false }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, unauthorized.StatusCode);

        var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        string? failedChild = null;
        StagedRepairSuccessor? origin = null;
        if (successor)
        {
            var beforeCalls = host.Chat.EngineerCalls;
            for (var i = 0; i < 3; i++)
            {
                host.Chat.EngineerScript.Enqueue(("invalid", null));
            }

            var failed = await AdmitRepairAsync(project, client, RepairRequest(proposal, "app.js", "index.html"));
            var failedCycle = JobId.Parse(Field(failed, "id"));
            failedChild = Field(failed, "runId");
            var failedJob = await host.Services.GetRequiredService<JobRunner>().WaitAsync(failedCycle, Token)
                .WaitAsync(TestLimits.Stuck, Token);
            Assert.Equal(JobState.Failed, failedJob.State);
            Assert.Equal("MODEL_OUTPUT_REJECTED", failedJob.ErrorCode);
            Assert.Equal(3, host.Chat.EngineerCalls - beforeCalls);

            await using (var db = await contexts.CreateDbContextAsync(Token))
            {
                origin = (await EfRepairCycleStore.CaptureStagedSuccessorAsync(db, project, failedCycle, Token)).Origin;
            }

            var previewUrl = RepairUrl(project) + "/" + failedCycle.Value + "/staged-successor-preview";
            var preview = await client.GetFromJsonAsync<StagedSuccessorPreview>(previewUrl, Token);
            Assert.NotNull(preview);
            Assert.Equal(project.Value, preview.ProjectId);
            Assert.Equal(failedCycle.Value, preview.FailedCycleId);
            Assert.Equal(failedChild, preview.FailedChildRunId);
            Assert.Equal(origin.FailedBindingSha256, preview.FailedBindingSha256);
            Assert.Equal(origin.FailedEvidenceSha256, preview.FailedEvidenceSha256);
            Assert.Equal(origin.Confirmation(), preview.Confirmation);
            Assert.Equal(proposal.Id, preview.ProposalId);
            Assert.Equal(proposal.TriageSha256, preview.TriageSha256);
            Assert.Equal(proposal.Revision, preview.TriageRevision);
            Assert.Equal(new[] { "app.js", "index.html" }, preview.Paths);
            using var foreignPreview = await client.GetAsync(RepairUrl(ProjectId.New()) + "/" + failedCycle.Value + "/staged-successor-preview", Token);
            Assert.Equal(HttpStatusCode.NotFound, foreignPreview.StatusCode);
            using var anonymous = host.CreateClient();
            using var deniedPreview = await anonymous.GetAsync(previewUrl, Token);
            Assert.Equal(HttpStatusCode.Unauthorized, deniedPreview.StatusCode);
            Assert.Equal(3, host.Chat.EngineerCalls - beforeCalls);

            using var ordinary = await client.PostAsJsonAsync(RepairUrl(project), request, Token);
            Assert.Equal(HttpStatusCode.Conflict, ordinary.StatusCode);
            request = request with
            {
                FailedCycleId = failedCycle.Value,
                SuccessorConfirmation = origin.Confirmation(),
            };
            using var wrong = await client.PostAsJsonAsync(RepairUrl(project), request with
            {
                SuccessorConfirmation = "AUTHORIZE STAGED REPAIR SUCCESSOR " + new string('0', 64),
            }, Token);
            Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
            Assert.Equal(3, host.Chat.EngineerCalls - beforeCalls);
        }

        var gate = new ScriptedChat.ReplyGate();
        var calls = host.Chat.EngineerCalls;
        host.Chat.EngineerScript.Enqueue((StagedHtmlReply, null));
        host.Chat.EngineerScript.Enqueue((rejected ? "invalid" : StagedJsReply, gate));
        if (rejected)
        {
            host.Chat.EngineerScript.Enqueue(("invalid", null));
            host.Chat.EngineerScript.Enqueue(("invalid", null));
        }

        string child;
        string cycle;
        var triggerInstalled = false;
        try
        {
            var admitted = await AdmitRepairAsync(project, client, request);
            child = Field(admitted, "runId");
            cycle = Field(admitted, "id");
            Assert.Equal(StagedRepairProtocol.Version, Field(admitted, "stagedProtocol"));
            await gate.Entered.Task.WaitAsync(TestLimits.Stuck, Token);
            var during = await ReadSourceAsync(project, child);
            Assert.Equal(parent.State.SourceFingerprint(), during.State.SourceFingerprint());
            Assert.False(during.State.HasReviewableSource);
            await using (var db = await contexts.CreateDbContextAsync(Token))
            {
                Assert.False(await db.EngineeringSourceWrites.AnyAsync(write => write.RunId == child, Token));
                Assert.False(await db.EngineeringSourceProvenance.AnyAsync(proof => proof.RunId == child, Token));
            }

            var runner = host.Services.GetRequiredService<JobRunner>();
            if (control == "rollback")
            {
                await using var db = await contexts.CreateDbContextAsync(Token);
                // Inject a storage failure on the second write receipt, after source and first receipt
                // have been sent to SQLite but before the transaction commits.
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER staged_test_abort_second_write BEFORE INSERT ON engineering_source_writes
                    WHEN (SELECT COUNT(*) FROM engineering_source_writes WHERE run_id = NEW.run_id) = 1
                    BEGIN SELECT RAISE(ABORT, 'scripted second receipt failure'); END;
                    """, Token);
                triggerInstalled = true;
            }
            else if (control == "cancel")
            {
                (await client.PostAsync(RepairUrl(project) + "/" + cycle + "/cancel", null, Token)).EnsureSuccessStatusCode();
            }
            else if (control == "restart")
            {
                await runner.RecoverAsync(Token);
                await host.Services.GetRequiredService<EngineeringService>().RecoverAsync(Token);
                await Assert.ThrowsAsync<DomainException>(() => runner.ResumeAsync(JobId.Parse(cycle), Token));
            }

            gate.Release.TrySetResult();
            var job = await runner.WaitAsync(JobId.Parse(cycle), Token).WaitAsync(TestLimits.Stuck, Token);
            Assert.Equal(control switch
            {
                "success" or "successor" => JobState.Succeeded,
                "cancel" => JobState.Cancelled,
                "restart" => JobState.Interrupted,
                _ => JobState.Failed,
            }, job.State);
            if (control == "restart")
            {
                await WaitForCycleStoppedAsync(client, project, cycle);
            }

            Assert.Equal(rejected ? 4 : 2, host.Chat.EngineerCalls - calls);
        }
        finally
        {
            gate.Release.TrySetResult();
            host.Chat.EngineerScript.Clear();
            if (triggerInstalled)
            {
                await using var db = await contexts.CreateDbContextAsync(Token);
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER staged_test_abort_second_write;", Token);
            }
        }

        var final = await ReadSourceAsync(project, child);
        Assert.Equal(parent.State.SourceFingerprint(), (await ReadSourceAsync(project, run)).State.SourceFingerprint());
        Assert.Equal(parent.LineageSha256, (await ReadSourceAsync(project, run)).LineageSha256);
        await using var check = await contexts.CreateDbContextAsync(Token);
        var writes = await check.EngineeringSourceWrites.AsNoTracking().Where(write => write.RunId == child)
            .OrderBy(write => write.Sequence).ToListAsync(Token);
        var proofs = await check.EngineeringSourceProvenance.AsNoTracking().Where(proof => proof.RunId == child).ToListAsync(Token);
        Assert.Equal(succeeds ? 2 : 0, writes.Count);
        Assert.Equal(succeeds ? 2 : 0, proofs.Count);
        Assert.Equal(succeeds ? 1 : 0, await check.AtlasLedger.CountAsync(entry => entry.RunId == child, Token));
        if (successor)
        {
            var old = await ReadSourceAsync(project, failedChild!);
            Assert.Equal(EngineeringRunStatus.Failed, old.State.Run.Status);
            Assert.Equal(parent.State.SourceFingerprint(), old.State.SourceFingerprint());
            Assert.Null(old.LineageSha256);
            Assert.False(await check.EngineeringSourceWrites.AnyAsync(write => write.RunId == failedChild, Token));
            var recaptured = await EfRepairCycleStore.CaptureStagedSuccessorAsync(check, project, JobId.Parse(origin!.FailedCycleId), Token);
            Assert.Equal(origin, recaptured.Origin);
            using var consumed = await client.PostAsJsonAsync(RepairUrl(project), request, Token);
            Assert.Equal(HttpStatusCode.Conflict, consumed.StatusCode);
        }

        if (!succeeds)
        {
            Assert.Equal(parent.State.SourceFingerprint(), final.State.SourceFingerprint());
            Assert.False(final.State.HasReviewableSource);
            Assert.Null(final.LineageSha256);
            using var replay = await client.PostAsJsonAsync(RepairUrl(project), request, Token);
            Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
            return;
        }

        Assert.True(final.State.HasReviewableSource);
        Assert.True(Sha256Hex.IsValid(final.LineageSha256));
        Assert.Equal(writes[0].AfterSourceSha256, writes[1].BeforeSourceSha256);
        Assert.Equal(final.State.SourceFingerprint(), writes[1].AfterSourceSha256);
        if (host.RoleObservationEnabled)
        {
            foreach (var write in writes)
            {
                var receipt = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project.Value}/observatory/source-writes/{write.LeaseId}", Token);
                Assert.Equal("StagedAtomic", receipt.GetProperty("repair").GetProperty("mode").GetString());
                Assert.Equal(final.LineageSha256, receipt.GetProperty("repair").GetProperty("childLineageSha256").GetString());
                Assert.Equal(write.AfterSourceSha256, receipt.GetProperty("afterSourceSha256").GetString());
            }
        }
        Assert.Equal(StagedRepairProtocol.WorkItem(proposal.Id, 1), proofs.Single(proof => proof.LeaseId == writes[0].LeaseId).WorkItemId);
        Assert.Equal(StagedRepairProtocol.WorkItem(proposal.Id, 2), proofs.Single(proof => proof.LeaseId == writes[1].LeaseId).WorkItemId);
        if (!successor)
        {
            var replayed = await AdmitRepairAsync(project, client, request);
            Assert.Equal(cycle, Field(replayed, "id"));
        }
        Assert.Equal(2, host.Chat.EngineerCalls - calls);
        using var wrongProtocol = await client.PostAsJsonAsync(RepairUrl(project), request with { StagedProtocol = null }, Token);
        Assert.Equal(successor ? HttpStatusCode.BadRequest : HttpStatusCode.Conflict, wrongProtocol.StatusCode);
        if (successor)
        {
            // Removing only the protocol leaves an invalid successor envelope. Removing the whole
            // envelope is a valid ordinary request, but cannot replay a consumed successor.
            using var ordinaryReplay = await client.PostAsJsonAsync(RepairUrl(project), request with
            {
                StagedProtocol = null,
                FailedCycleId = null,
                SuccessorConfirmation = null,
            }, Token);
            Assert.Equal(HttpStatusCode.Conflict, ordinaryReplay.StatusCode);
            using var consumedPreview = await client.GetAsync(RepairUrl(project) + "/" + origin!.FailedCycleId + "/staged-successor-preview", Token);
            Assert.Equal(HttpStatusCode.Conflict, consumedPreview.StatusCode);
            Assert.Equal(2, await check.Jobs.CountAsync(row => row.ProjectId == project &&
                row.Kind == "engineering.repair", Token));
            Assert.Equal(3, await check.EngineeringRuns.CountAsync(row => row.ProjectId == project, Token));
            Assert.Equal(2, host.Chat.EngineerCalls - calls);
        }

        var oldLead = host.Chat.LeadRecheckReply;
        try
        {
            host.Chat.LeadRecheckReply = RecheckAddressedReply.Replace("{REVIEW}", proposal.Snapshot.ReviewId, StringComparison.Ordinal);
            var recheck = await RecheckToCompletionAsync(project, cycle, client);
            var findings = recheck.GetProperty("findings").EnumerateArray().ToArray();
            Assert.Equal(2, findings.Length);
            Assert.All(findings, finding =>
            {
                Assert.Equal("Addressed", Field(finding, "verdict"));
                Assert.Equal("Open", Field(finding, "state"));
            });
        }
        finally
        {
            host.Chat.LeadRecheckReply = oldLead;
        }

        if (successor)
        {
            var prefix = "engineering:" + failedChild + ":";
            var historical = await check.InferenceLeases.AsNoTracking().FirstAsync(row =>
                row.ProjectId == project && row.ReferenceId.StartsWith(prefix), Token);
            await check.InferenceLeases.Where(row => row.Id == historical.Id).ExecuteUpdateAsync(
                set => set.SetProperty(row => row.ResponseSha256, Sha256Hex.Of("tampered failed receipt").Value), Token);
            Assert.Null((await ReadSourceAsync(project, child)).LineageSha256);
            await check.InferenceLeases.Where(row => row.Id == historical.Id).ExecuteUpdateAsync(
                set => set.SetProperty(row => row.ResponseSha256, historical.ResponseSha256), Token);
            Assert.Equal(final.LineageSha256, (await ReadSourceAsync(project, child)).LineageSha256);
        }

        // Changing a staged receipt's exact replacement digest invalidates the child on readback.
        var lease = writes[1].LeaseId;
        await check.EngineeringSourceProvenance.Where(proof => proof.LeaseId == lease).ExecuteUpdateAsync(
            set => set.SetProperty(proof => proof.ChangesSha256, Sha256Hex.Of("tampered").Value), Token);
        Assert.Null((await ReadSourceAsync(project, child)).LineageSha256);
    }
}
