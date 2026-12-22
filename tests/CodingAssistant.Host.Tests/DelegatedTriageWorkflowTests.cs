using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static string TriageUrl(ProjectId project, CollaborationView session) =>
        CollaborationUrl(project) + "/" + session.Id + "/triage";

    private static string AdaptiveUrl(ProjectId project, CollaborationView session, string proposalId) =>
        CollaborationUrl(project) + "/" + session.Id + "/adaptive-work-plan?proposalId=" + proposalId;

    private async Task<(CollaborationView Session, RepairProposalView Proposal, StartDelegatedTriageRequest Request)>
        PrepareTriageAsync(ProjectId project, string run, HttpClient client)
    {
        var session = await StartCollaborationAsync(client, project, run);
        var review = await LeadWithFindingAsync(project, run, client);
        var proposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, review.Id));
        var request = new StartDelegatedTriageRequest(HexId.New(), session.Revision, session.BindingSha256, proposal.Id,
            proposal.ProposalSha256, proposal.TriageSha256, proposal.Revision, "index.html", 0);
        return (session, proposal, request);
    }

    private static async Task<DelegatedTriageView> PostTriageAsync(HttpClient client, string url, StartDelegatedTriageRequest request)
    {
        using var response = await client.PostAsJsonAsync(url, request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"Triage admission failed ({(int)response.StatusCode}): {body}");
        return JsonSerializer.Deserialize<DelegatedTriageView>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private async Task<Job> WaitTriageAsync(DelegatedTriageView view) =>
        await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(view.Id), Token)
            .WaitAsync(TimeSpan.FromSeconds(20), Token);

    [Fact]
    public async Task Technical_lead_triage_appends_exact_receipt_and_adaptive_plan_without_repair_or_plan_approval()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, proposal, request) = await PrepareTriageAsync(project, run, client);
        var url = TriageUrl(project, session);
        var before = (await client.GetFromJsonAsync<AdaptiveRemediationView>(AdaptiveUrl(project, session, proposal.Id), Token))!;
        Assert.Equal("ClassifyFinding", Assert.Single(before.Plan.Actions).Kind);
        Assert.Empty(before.Plan.RepairCandidatePaths);
        var calls = host.Chat.TriageCalls;
        var engineerCalls = host.Chat.EngineerCalls;
        using var wrong = await client.PostAsJsonAsync(url, request with { TriageSha256 = Sha256Hex.Of("wrong").Value }, Token);
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        var view = await PostTriageAsync(client, url, request);
        Assert.Equal(JobState.Succeeded, (await WaitTriageAsync(view)).State);
        Assert.Equal(view.Id, (await PostTriageAsync(client, url, request)).Id);
        Assert.Equal(calls + 1, host.Chat.TriageCalls);

        var saved = (await client.GetFromJsonAsync<RepairProposalView>(ProposalUrl(project) + "/" + proposal.Id + "/triage", Token))!;
        var decision = Assert.Single(saved.Decisions);
        var receipt = Assert.IsType<CodingAssistant.Domain.Collaboration.DelegatedTriageReceipt>(decision.Delegated);
        Assert.Equal("ImplementationDefect", decision.Classification);
        Assert.Equal(view.Id, receipt.JobId);
        Assert.Equal(proposal.Snapshot.Findings[0].Reference, receipt.Binding.Finding);
        Assert.Equal(proposal.TriageSha256, receipt.Binding.TriageSha256);
        Assert.False(saved.SourceWriteAuthorized);
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync(Token);
        var lease = await db.InferenceLeases.SingleAsync(l => l.Id == receipt.LeaseId, Token);
        Assert.Equal(AgentRole.TechnicalLead, lease.Role);
        Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
        Assert.Equal(Sha256Hex.Of(host.Chat.TriageReply).Value, lease.ResponseSha256);

        var after = (await client.GetFromJsonAsync<AdaptiveRemediationView>(AdaptiveUrl(project, session, proposal.Id), Token))!;
        Assert.NotEqual(before.BindingSha256, after.BindingSha256);
        Assert.Equal(after.Plan.Digest(), after.BindingSha256);
        Assert.Equal(["index.html"], after.Plan.RepairCandidatePaths);
        var repair = Assert.Single(after.Plan.Actions, a => a.Kind == "ScopedRepair");
        var recheck = Assert.Single(after.Plan.Actions, a => a.Kind == "IndependentRecheck");
        Assert.Equal([repair.Id], recheck.DependsOn);
        Assert.Equal(receipt.RootCauseHypothesis, repair.RootCauseHypothesis);
        Assert.False(after.Plan.ApprovedPlanChanged);
        Assert.False(after.Plan.SourceWriteAuthorized);
        Assert.False(after.Plan.Verified);
        Assert.Equal(engineerCalls, host.Chat.EngineerCalls);
        Assert.Equal(proposal.Snapshot.SourceSha256, (await ReadSourceAsync(project, run)).State.SourceFingerprint());

        var other = await host.SeedProjectAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(TriageUrl(other.Id, session), Token)).StatusCode);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("revoke")]
    [InlineData("owner")]
    public async Task Late_delegated_classification_cannot_overwrite_new_authority_or_owner_triage(string stop)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, proposal, request) = await PrepareTriageAsync(project, run, client);
        var gate = new ScriptedChat.ReplyGate();
        host.Chat.TriageGate = gate;
        try
        {
            var view = await PostTriageAsync(client, TriageUrl(project, session), request);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
            if (stop == "cancel")
            {
                using var cancelled = await client.PostAsJsonAsync(CollaborationUrl(project) + "/" + session.Id + "/cancel",
                    SessionChange(session, "CANCEL"), Token);
                cancelled.EnsureSuccessStatusCode();
            }
            else if (stop == "revoke")
            {
                var hash = session.Binding.PolicySha256;
                using var revoked = await client.PostAsJsonAsync($"/api/projects/{project}/engineering-delegation/revoke",
                    new { revision = session.Binding.PolicyRevision, policySha256 = hash, confirmation = "REVOKE " + hash }, Token);
                revoked.EnsureSuccessStatusCode();
            }
            else
            {
                using var classified = await client.PostAsJsonAsync(ProposalUrl(project) + "/" + proposal.Id + "/triage",
                    ClassifyRequest(proposal, "NeedsVerification"), Token);
                classified.EnsureSuccessStatusCode();
            }

            gate.Release.TrySetResult();
            Assert.Equal(stop == "cancel" ? JobState.Cancelled : JobState.Failed, (await WaitTriageAsync(view)).State);
            var saved = (await client.GetFromJsonAsync<RepairProposalView>(ProposalUrl(project) + "/" + proposal.Id + "/triage", Token))!;
            if (stop == "owner")
            {
                var decision = Assert.Single(saved.Decisions);
                Assert.Equal("NeedsVerification", decision.Classification);
                Assert.Null(decision.Delegated);
            }
            else
            {
                Assert.Empty(saved.Decisions);
            }
        }
        finally
        {
            gate.Release.TrySetResult();
            host.Chat.TriageGate = null;
        }
    }

    [Fact]
    public async Task Triage_recovers_from_two_bad_replies_and_records_the_accepted_lease()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, proposal, request) = await PrepareTriageAsync(project, run, client);
        var calls = host.Chat.TriageCalls;
        host.Chat.TriageReplies.Enqueue("```json\n{\"classification\":");
        host.Chat.TriageReplies.Enqueue("""{"classification":"Verified","rationale":"Invented verification.","rootCauseHypothesis":"Invented root cause."}""");

        var view = await PostTriageAsync(client, TriageUrl(project, session), request);

        Assert.Equal(JobState.Succeeded, (await WaitTriageAsync(view)).State);
        Assert.Equal(calls + 3, host.Chat.TriageCalls);
        var saved = (await client.GetFromJsonAsync<RepairProposalView>(ProposalUrl(project) + "/" + proposal.Id + "/triage", Token))!;
        var decision = Assert.Single(saved.Decisions);
        Assert.Equal("ImplementationDefect", decision.Classification);
        Assert.Equal(Sha256Hex.Of(host.Chat.TriageReply).Value, decision.Delegated!.ResponseSha256);
        Assert.False(saved.SourceWriteAuthorized);
    }

    [Fact]
    public async Task Missing_accepted_classification_lease_invalidates_adaptive_authority()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, proposal, request) = await PrepareTriageAsync(project, run, client);
        var view = await PostTriageAsync(client, TriageUrl(project, session), request);
        Assert.Equal(JobState.Succeeded, (await WaitTriageAsync(view)).State);
        var saved = (await client.GetFromJsonAsync<RepairProposalView>(ProposalUrl(project) + "/" + proposal.Id + "/triage", Token))!;
        var receipt = Assert.Single(saved.Decisions).Delegated!;
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await factory.CreateDbContextAsync(Token))
        {
            var lease = await db.InferenceLeases.SingleAsync(l => l.Id == receipt.LeaseId, Token);
            db.InferenceLeases.Remove(lease);
            await db.SaveChangesAsync(Token);
        }

        var stale = (await client.GetFromJsonAsync<RepairProposalView>(ProposalUrl(project) + "/" + proposal.Id + "/triage", Token))!;
        Assert.False(stale.Current);
        Assert.Empty(stale.CandidatePaths);
        using var denied = await client.GetAsync(AdaptiveUrl(project, session, proposal.Id), Token);
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
    }

    [Fact]
    public async Task Invalid_triage_replies_stop_after_three_attempts_and_leave_the_finding_for_the_owner()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, proposal, request) = await PrepareTriageAsync(project, run, client);
        var original = host.Chat.TriageReply;
        var calls = host.Chat.TriageCalls;
        try
        {
            host.Chat.TriageReply = """{"classification":"Verified","rationale":"Invented verification.","rootCauseHypothesis":"Invented root cause."}""";
            var view = await PostTriageAsync(client, TriageUrl(project, session), request);
            Assert.Equal(JobState.Failed, (await WaitTriageAsync(view)).State);
            Assert.Equal(calls + 3, host.Chat.TriageCalls);
            var saved = (await client.GetFromJsonAsync<RepairProposalView>(ProposalUrl(project) + "/" + proposal.Id + "/triage", Token))!;
            Assert.Equal(proposal.TriageSha256, saved.TriageSha256);
            Assert.Empty(saved.Decisions);
        }
        finally
        {
            host.Chat.TriageReply = original;
        }
    }
}
