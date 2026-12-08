using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
    [InlineData(true)]
    [InlineData(false)]
    public async Task Staged_repair_keeps_first_stage_private_and_commits_all_or_none(bool succeeds)
    {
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

        var gate = new ScriptedChat.ReplyGate();
        var calls = host.Chat.EngineerCalls;
        host.Chat.EngineerScript.Enqueue((StagedHtmlReply, null));
        host.Chat.EngineerScript.Enqueue((succeeds ? StagedJsReply : "invalid", gate));
        if (!succeeds)
        {
            host.Chat.EngineerScript.Enqueue(("invalid", null));
            host.Chat.EngineerScript.Enqueue(("invalid", null));
        }

        var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        string child;
        string cycle;
        try
        {
            var admitted = await AdmitRepairAsync(project, client, request);
            child = Field(admitted, "runId");
            cycle = Field(admitted, "id");
            Assert.Equal(StagedRepairProtocol.Version, Field(admitted, "stagedProtocol"));
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
            var during = await ReadSourceAsync(project, child);
            Assert.Equal(parent.State.SourceFingerprint(), during.State.SourceFingerprint());
            Assert.False(during.State.HasReviewableSource);
            await using (var db = await contexts.CreateDbContextAsync(Token))
            {
                Assert.False(await db.EngineeringSourceWrites.AnyAsync(write => write.RunId == child, Token));
                Assert.False(await db.EngineeringSourceProvenance.AnyAsync(proof => proof.RunId == child, Token));
            }

            gate.Release.TrySetResult();
            var job = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycle), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(succeeds ? JobState.Succeeded : JobState.Failed, job.State);
            Assert.Equal(succeeds ? 2 : 4, host.Chat.EngineerCalls - calls);
        }
        finally
        {
            gate.Release.TrySetResult();
            host.Chat.EngineerScript.Clear();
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
        Assert.Equal(StagedRepairProtocol.WorkItem(proposal.Id, 1), proofs.Single(proof => proof.LeaseId == writes[0].LeaseId).WorkItemId);
        Assert.Equal(StagedRepairProtocol.WorkItem(proposal.Id, 2), proofs.Single(proof => proof.LeaseId == writes[1].LeaseId).WorkItemId);
        var replayed = await AdmitRepairAsync(project, client, request);
        Assert.Equal(cycle, Field(replayed, "id"));
        Assert.Equal(2, host.Chat.EngineerCalls - calls);
        using var wrongProtocol = await client.PostAsJsonAsync(RepairUrl(project), request with { StagedProtocol = null }, Token);
        Assert.Equal(HttpStatusCode.Conflict, wrongProtocol.StatusCode);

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

        // Changing a staged receipt's exact replacement digest invalidates the child on readback.
        var lease = writes[1].LeaseId;
        await check.EngineeringSourceProvenance.Where(proof => proof.LeaseId == lease).ExecuteUpdateAsync(
            set => set.SetProperty(proof => proof.ChangesSha256, Sha256Hex.Of("tampered").Value), Token);
        Assert.Null((await ReadSourceAsync(project, child)).LineageSha256);
    }
}
