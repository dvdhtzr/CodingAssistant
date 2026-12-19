using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static string GrantUrl(ProjectId project, CollaborationView session) =>
        CollaborationUrl(project) + "/" + session.Id + "/repair-grants";

    private static string DelegatedRepairUrl(ProjectId project, CollaborationView session) =>
        CollaborationUrl(project) + "/" + session.Id + "/repairs";

    private async Task<DelegatedRepairGrantView> ApproveGrantAsync(ProjectId project, CollaborationView session, HttpClient client)
    {
        var url = GrantUrl(project, session);
        var id = HexId.New();
        var previewRequest = new PreviewRepairGrantRequest(id, ["index.html"]);
        using var previewResponse = await client.PostAsJsonAsync(url + "/preview", previewRequest, Token);
        previewResponse.EnsureSuccessStatusCode();
        var preview = (await previewResponse.Content.ReadFromJsonAsync<DelegatedRepairGrantPreview>(Token))!;
        Assert.Equal(preview.Binding.Digest(), preview.BindingSha256);
        var approval = new ApproveRepairGrantRequest(id, ["index.html"], preview.BindingSha256,
            "AUTHORIZE REPAIR " + preview.BindingSha256);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, approval with
        {
            Confirmation = "START " + preview.BindingSha256,
        }, Token)).StatusCode);
        using var approved = await client.PostAsJsonAsync(url, approval, Token);
        approved.EnsureSuccessStatusCode();
        var grant = (await approved.Content.ReadFromJsonAsync<DelegatedRepairGrantView>(Token))!;
        Assert.True(grant.CanAdmit);
        using var replay = await client.PostAsJsonAsync(url, approval, Token);
        replay.EnsureSuccessStatusCode();
        Assert.Equal(grant.BindingSha256, (await replay.Content.ReadFromJsonAsync<DelegatedRepairGrantView>(Token))!.BindingSha256);
        return grant;
    }

    private async Task<(CollaborationView Session, DelegatedRepairGrantView Grant, DelegatedRepairRequest Request)>
        PrepareDelegatedRepairAsync(ProjectId project, string run, HttpClient client, bool delegatedTriage = false)
    {
        var session = await StartCollaborationAsync(client, project, run, repair: true);
        var grant = await ApproveGrantAsync(project, session, client);
        RepairProposalView classified;
        if (delegatedTriage)
        {
            var review = await LeadWithFindingAsync(project, run, client);
            var proposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, review.Id));
            var triage = await PostTriageAsync(client, TriageUrl(project, session),
                new StartDelegatedTriageRequest(HexId.New(), session.Revision, session.BindingSha256, proposal.Id,
                    proposal.ProposalSha256, proposal.TriageSha256, proposal.Revision, "index.html", 0));
            Assert.Equal(JobState.Succeeded, (await WaitTriageAsync(triage)).State);
            classified = (await client.GetFromJsonAsync<RepairProposalView>(ProposalUrl(project) + "/" + proposal.Id + "/triage", Token))!;
            Assert.NotNull(Assert.Single(classified.Decisions).Delegated);
        }
        else
        {
            classified = await ClassifiedProposalAsync(project, run, client);
        }
        var source = await ReadSourceAsync(project, run);
        var task = source.State.Sources.Single(f => f.Path == "index.html").LastWorkItemId;
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync(Token);
        var assignment = await db.EngineeringMessages.Where(m => m.ProjectId == project && m.RunId == run &&
            m.Kind == EngineeringMessageKind.TaskAssignment && m.WorkItemId == task).SingleAsync(Token);
        var original = host.Chat.DecisionReply;
        try
        {
            host.Chat.DecisionReply = """{"toAgent":"ProductOwner","kind":"RepairRequested","summary":"Repair the classified entry point defect.","requestedRole":"SoftwareEngineer"}""";
            var decision = await PostDecisionAsync(client, DecisionUrl(project, session),
                new StartCollaborationDecisionRequest(HexId.New(), session.Revision, session.BindingSha256, assignment.Sequence));
            Assert.Equal(JobState.Succeeded, (await WaitDecisionAsync(decision)).State);
            Assert.Equal("DecisionCommitted", (await ReadDecisionAsync(client, DecisionUrl(project, session))).Outcome);
            var request = new DelegatedRepairRequest(grant.Binding.GrantId, grant.BindingSha256, decision.Id,
                classified.Id, classified.ProposalSha256, classified.TriageSha256, classified.Revision, ["index.html"]);
            return (session, grant, request);
        }
        finally
        {
            host.Chat.DecisionReply = original;
        }
    }

    private async Task<RepairCycleView> StartDelegatedRepairAsync(ProjectId project, CollaborationView session,
        DelegatedRepairRequest request, HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(DelegatedRepairUrl(project, session), request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"Delegated repair admission failed ({(int)response.StatusCode}): {body}");
        return JsonSerializer.Deserialize<RepairCycleView>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private async Task<DelegatedRepairGrantView> ReadGrantAsync(ProjectId project, CollaborationView session) =>
        Assert.Single(await host.Services.GetRequiredService<IDelegatedRepairGrantStore>().ListAsync(project, session.Id, Token));

    private static ChangeCollaborationRequest RevokeGrant(DelegatedRepairGrantView grant) =>
        new(grant.Revision, grant.BindingSha256, "REVOKE REPAIR " + grant.BindingSha256);

    [Fact]
    public async Task Review_only_session_cannot_approve_a_repair_grant()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, run);
        using var response = await client.PostAsJsonAsync(GrantUrl(project, session) + "/preview",
            new PreviewRepairGrantRequest(HexId.New(), ["index.html"]), Token);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delegated_repair_consumes_grant_once_and_commits_exact_child_without_manual_owner_flag(bool delegatedTriage)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, grant, request) = await PrepareDelegatedRepairAsync(project, run, client, delegatedTriage);
        var before = await ReadSourceAsync(project, run);
        var original = host.Chat.EngineerReply;
        try
        {
            host.Chat.EngineerReply = ScopedRepairReply;
            var calls = host.Chat.EngineerCalls;
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(DelegatedRepairUrl(project, session),
                request with { TriageSha256 = Sha256Hex.Of("wrong").Value }, Token)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(DelegatedRepairUrl(project, session),
                request with { GrantId = HexId.New() }, Token)).StatusCode);
            Assert.True((await ReadGrantAsync(project, session)).CanAdmit);

            var cycle = await StartDelegatedRepairAsync(project, session, request, client);
            var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycle.Id), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(JobState.Succeeded, finished.State);
            Assert.Equal(grant.Binding.GrantId, cycle.GrantId);
            var consumed = await ReadGrantAsync(project, session);
            Assert.Equal("Consumed", consumed.State);
            Assert.Equal(cycle.Id, consumed.ConsumedJobId);
            Assert.False(consumed.CanAdmit);
            Assert.Equal(cycle.Id, (await StartDelegatedRepairAsync(project, session, request, client)).Id);
            Assert.Equal(calls + 1, host.Chat.EngineerCalls);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(DelegatedRepairUrl(project, session),
                request with { DecisionId = HexId.New() }, Token)).StatusCode);
            var child = await ReadSourceAsync(project, cycle.RunId);
            Assert.Equal(RepairedIndex + "\n", Assert.Single(child.State.Sources).Content);
            Assert.Equal(before.State.SourceFingerprint(), (await ReadSourceAsync(project, run)).State.SourceFingerprint());
            var view = await client.GetFromJsonAsync<RepairCycleView>(RepairUrl(project) + "/" + cycle.Id, Token);
            Assert.False(view!.SourceWriteAuthorized);
            Assert.False(view.ExecutionEnabled);
            Assert.False(view.Verified);
            Assert.Equal("Open", view.FindingsState);
            var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await factory.CreateDbContextAsync(Token);
            Assert.Single(await db.EngineeringSourceWrites.Where(w => w.RunId == cycle.RunId).ToListAsync(Token));
            Assert.Single(await db.Jobs.Where(j => j.ProjectId == project && j.Kind == RepairCycleHandler.JobKind).ToListAsync(Token));
        }
        finally
        {
            host.Chat.EngineerReply = original;
        }
    }

    [Fact]
    public async Task Owner_grant_revocation_stops_associated_job_without_refunding_authority()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, _, request) = await PrepareDelegatedRepairAsync(project, run, client);
        var gate = new ScriptedChat.ReplyGate();
        var original = host.Chat.EngineerReply;
        host.Chat.EngineerReply = ScopedRepairReply;
        host.Chat.EngineerGate = gate;
        try
        {
            var cycle = await StartDelegatedRepairAsync(project, session, request, client);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
            var grant = await ReadGrantAsync(project, session);
            using var revoked = await client.PostAsJsonAsync(GrantUrl(project, session) + "/" + grant.Binding.GrantId + "/revoke",
                RevokeGrant(grant), Token);
            revoked.EnsureSuccessStatusCode();
            var stopped = (await revoked.Content.ReadFromJsonAsync<DelegatedRepairGrantView>(Token))!;
            Assert.Equal("Revoked", stopped.State);
            Assert.Equal(cycle.Id, stopped.ConsumedJobId);
            Assert.False(stopped.CanAdmit);
            gate.Release.TrySetResult();
            var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycle.Id), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(JobState.Cancelled, finished.State);
            Assert.False((await ReadSourceAsync(project, cycle.RunId)).State.HasReviewableSource);
            Assert.Equal(cycle.Id, (await StartDelegatedRepairAsync(project, session, request, client)).Id);
        }
        finally
        {
            gate.Release.TrySetResult();
            host.Chat.EngineerGate = null;
            host.Chat.EngineerReply = original;
        }
    }

    [Theory]
    [InlineData("grant")]
    [InlineData("policy")]
    [InlineData("session")]
    public async Task Delegated_repair_commit_boundary_refuses_late_response_after_authority_invalidation(string stop)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, _, request) = await PrepareDelegatedRepairAsync(project, run, client);
        var before = await ReadSourceAsync(project, run);
        var gate = new ScriptedChat.ReplyGate();
        var original = host.Chat.EngineerReply;
        host.Chat.EngineerReply = ScopedRepairReply;
        host.Chat.EngineerGate = gate;
        try
        {
            var cycle = await StartDelegatedRepairAsync(project, session, request, client);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
            var store = host.Services.GetRequiredService<IRepairCycleStore>();
            var jobId = JobId.Parse(cycle.Id);
            var work = await store.RequireWorkAsync(project, jobId, cycle.BindingSha256, Token);
            // Persist an otherwise eligible synthetic accepted response to exercise the actual commit boundary.
            // Do not use the cancellation service: the child and job must remain running when authority changes.
            var responseHash = Sha256Hex.Of("commit boundary fixture").Value;
            var lease = InferenceLease.Start(project, AgentRole.SoftwareEngineer,
                EngineeringRunState.ReferenceFor(cycle.RunId, RepairCycleBinding.WorkItemIdFor(request.ProposalId!)),
                work.Binding.ParentSourceSha256, work.Binding.Model, DateTimeOffset.UtcNow);
            lease.Observe(new ResponseObservation(work.Binding.ModelDigest, work.Binding.ModelDigest, responseHash));
            lease.Finish(InferenceLeaseState.ResponseAccepted, DateTimeOffset.UtcNow);
            var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using (var db = await factory.CreateDbContextAsync(Token))
            {
                db.InferenceLeases.Add(lease);
                await db.SaveChangesAsync(Token);
            }

            switch (stop)
            {
                case "grant":
                    var consumed = await ReadGrantAsync(project, session);
                    await host.Services.GetRequiredService<IDelegatedRepairGrantStore>().RevokeAsync(project, session.Id,
                        consumed.Binding.GrantId, RevokeGrant(consumed), Token);
                    break;
                case "policy":
                    var hash = session.Binding.PolicySha256;
                    using (var revoked = await client.PostAsJsonAsync($"/api/projects/{project}/engineering-delegation/revoke",
                        new { revision = session.Binding.PolicyRevision, policySha256 = hash, confirmation = "REVOKE " + hash }, Token))
                    {
                        revoked.EnsureSuccessStatusCode();
                    }
                    break;
                default:
                    await host.Services.GetRequiredService<ICollaborationStore>().CancelAsync(project, session.Id,
                        SessionChange(session, "CANCEL"), Token);
                    break;
            }

            var running = await store.GetAsync(project, jobId, Token);
            Assert.Equal("Running", running.RunStatus);
            Assert.False(running.SourceWriteAuthorized);
            var changes = new EngineeringChangeSet("Repair the notes listing.",
                [new EngineeringFileChange("index.html", "Browser entry point", RepairedIndex)], []);
            var refused = await Assert.ThrowsAsync<DomainException>(() =>
                store.CompleteAsync(project, jobId, cycle.BindingSha256, changes, responseHash, DateTimeOffset.UtcNow, Token));
            Assert.Equal(stop == "session" ? ErrorCode.StaleRevision : ErrorCode.DelegationNotAuthorized, refused.Error);
            await using (var db = await factory.CreateDbContextAsync(Token))
            {
                Assert.Empty(await db.EngineeringSourceWrites.Where(w => w.RunId == cycle.RunId).ToListAsync(Token));
                Assert.Empty(await db.AtlasLedger.Where(e => e.RunId == cycle.RunId).ToListAsync(Token));
            }

            gate.Release.TrySetResult();
            var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(jobId, Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(JobState.Failed, finished.State);
            var child = await ReadSourceAsync(project, cycle.RunId);
            Assert.False(child.State.HasReviewableSource);
            Assert.Equal(before.State.SourceFingerprint(), child.State.SourceFingerprint());
            Assert.Equal(cycle.Id, (await ReadGrantAsync(project, session)).ConsumedJobId);
        }
        finally
        {
            gate.Release.TrySetResult();
            host.Chat.EngineerGate = null;
            host.Chat.EngineerReply = original;
        }
    }
}
