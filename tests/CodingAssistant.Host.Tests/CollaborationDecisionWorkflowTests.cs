using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private async Task<StartCollaborationDecisionRequest> DecisionRequestAsync(ProjectId project, CollaborationView session)
    {
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync(Token);
        var assignment = await db.EngineeringMessages.Where(m => m.ProjectId == project && m.RunId == session.Binding.RunId &&
            m.Kind == EngineeringMessageKind.TaskAssignment).OrderBy(m => m.Sequence).FirstAsync(Token);
        return new(HexId.New(), session.Revision, session.BindingSha256, assignment.Sequence);
    }

    private static string DecisionUrl(ProjectId project, CollaborationView session) => CollaborationUrl(project) + "/" + session.Id + "/decisions";

    private static async Task<CollaborationDecisionView> PostDecisionAsync(HttpClient client, string url, StartCollaborationDecisionRequest request)
    {
        using var response = await client.PostAsJsonAsync(url, request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"Decision admission failed ({(int)response.StatusCode}): {body}");
        return JsonSerializer.Deserialize<CollaborationDecisionView>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private async Task<Job> WaitDecisionAsync(CollaborationDecisionView decision) =>
        await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(decision.Id), Token)
            .WaitAsync(TimeSpan.FromSeconds(20), Token);

    private static async Task<CollaborationDecisionView> ReadDecisionAsync(HttpClient client, string url)
    {
        var body = await client.GetFromJsonAsync<JsonElement>(url, Token);
        var item = Assert.Single(body.GetProperty("decisions").EnumerateArray());
        return item.Deserialize<CollaborationDecisionView>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    [Fact]
    public async Task Technical_lead_job_commits_one_exact_lease_bound_message_and_dispatches_independent_lead_review()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, run);
        var request = await DecisionRequestAsync(project, session);
        var url = DecisionUrl(project, session);
        var calls = host.Chat.DecisionCalls;
        var engineerCalls = host.Chat.EngineerCalls;
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, request with { BindingSha256 = Sha256Hex.Of("wrong").Value }, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(url, request with { AssignmentSequence = long.MaxValue }, Token)).StatusCode);
        var decision = await PostDecisionAsync(client, url, request);
        var finished = await WaitDecisionAsync(decision);
        Assert.Equal(JobState.Succeeded, finished.State);
        Assert.Equal(1, finished.Attempt);
        var view = await ReadDecisionAsync(client, url);
        Assert.Equal("DecisionCommitted", view.Outcome);
        Assert.NotNull(view.MessageSequence);
        Assert.False(view.RepairAuthorized);
        Assert.False(view.ExecutionEnabled);
        Assert.False(view.Verified);
        Assert.Equal(decision.Id, (await PostDecisionAsync(client, url, request)).Id);
        Assert.Equal(calls + 1, host.Chat.DecisionCalls);
        Assert.Equal(engineerCalls, host.Chat.EngineerCalls);
        var store = host.Services.GetRequiredService<IAgentCommunicationStore>();
        var message = Assert.Single(await store.ListAsync(project, 0, AgentRole.TechnicalLead, "outbox", Token));
        Assert.Equal(view.MessageSequence, message.Sequence);
        Assert.Equal(AgentRole.ProductOwner, message.Proposal.To);
        Assert.Equal("LeadSoftwareEngineer", message.Proposal.Draft.RequestedRole);
        Assert.Equal("ReviewRequested", message.Proposal.Draft.Kind);
        var dispatched = Assert.Single(await host.Services.GetRequiredService<IDelegatedReviewStore>().ListAsync(project, session.Id, Token));
        Assert.Equal(decision.Id, dispatched.DecisionId);
        Assert.Equal(message.Sequence, dispatched.MessageSequence);
        Assert.Equal("LeadSoftwareEngineer", dispatched.Reviewer);
        Assert.Equal("ReviewAdmitted", view.ReviewDispatchState);
        Assert.Equal(dispatched.ReviewId, view.ReviewId);
        var reviewJob = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(dispatched.ReviewId), Token)
            .WaitAsync(TimeSpan.FromSeconds(20), Token);
        Assert.Equal(JobState.Succeeded, reviewJob.State);
        Assert.False(dispatched.RepairAuthorized);
        var replayResponse = await client.PostAsync(DecisionUrl(project, session) + "/" + decision.Id + "/review", null, Token);
        replayResponse.EnsureSuccessStatusCode();
        var replayReview = (await replayResponse.Content.ReadFromJsonAsync<DelegatedReviewView>(Token))!;
        Assert.Equal(dispatched.ReviewId, replayReview.ReviewId);
        Assert.Equal("Reviewed", replayReview.ReviewState);
        Assert.Single(await host.Services.GetRequiredService<IDelegatedReviewStore>().ListAsync(project, session.Id, Token));
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync(Token);
        var lease = await db.InferenceLeases.SingleAsync(l => l.Id == message.LeaseId, Token);
        Assert.Equal(AgentRole.TechnicalLead, lease.Role);
        Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
        Assert.Equal(Sha256Hex.Of(host.Chat.DecisionReply).Value, lease.ResponseSha256);
        Assert.DoesNotContain("Inspect the saved source", finished.PayloadJson, StringComparison.Ordinal);
        var other = await host.SeedProjectAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(DecisionUrl(other.Id, session), Token)).StatusCode);
    }

    [Fact]
    public async Task Technical_lead_malformed_decisions_end_in_a_recorded_host_choice_after_three_attempts()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, run);
        var request = await DecisionRequestAsync(project, session);
        var url = DecisionUrl(project, session);
        var original = host.Chat.DecisionReply;
        var calls = host.Chat.DecisionCalls;
        try
        {
            host.Chat.DecisionReply = """{"toAgent":"ProductOwner","kind":"TaskCompleted","summary":"Invented completion."}""";
            var decision = await PostDecisionAsync(client, url, request);
            Assert.Equal(JobState.Succeeded, (await WaitDecisionAsync(decision)).State);
            Assert.Equal(calls + 3, host.Chat.DecisionCalls);
            await AssertHostChoiceAsync(client, project, url, "ModelRepliesRejected", "ReviewRequested", "LeadSoftwareEngineer");
            Assert.Equal("ReviewAdmitted", (await ReadDecisionAsync(client, url)).ReviewDispatchState);
            // The invented completion was never saved.
            Assert.DoesNotContain(await host.Services.GetRequiredService<IAgentCommunicationStore>().ListAsync(project, 0, null, "all", Token),
                m => m.Proposal.Draft.Summary.Contains("Invented", StringComparison.Ordinal));
        }
        finally
        {
            host.Chat.DecisionReply = original;
        }
    }

    [Fact]
    public async Task Technical_lead_decision_recovers_from_two_bad_replies_and_publishes_only_the_accepted_one()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, run);
        var request = await DecisionRequestAsync(project, session);
        var url = DecisionUrl(project, session);
        var calls = host.Chat.DecisionCalls;
        const string wrapped = """
            Here is my decision:
            ```json
            {"ToAgent":"Product Owner","Kind":"reviewRequested","Summary":"Inspect the saved source.","RequestedRole":"lead software engineer"}
            ```
            """;
        host.Chat.DecisionReplies.Enqueue("I think a review would be best.");
        host.Chat.DecisionReplies.Enqueue("""{"toAgent":"ProductOwner","kind":"Escalate","summary":"Escalate this."}""");
        host.Chat.DecisionReplies.Enqueue(wrapped);

        var decision = await PostDecisionAsync(client, url, request);

        Assert.Equal(JobState.Succeeded, (await WaitDecisionAsync(decision)).State);
        Assert.Equal(calls + 3, host.Chat.DecisionCalls);
        Assert.Equal("ReviewAdmitted", (await ReadDecisionAsync(client, url)).ReviewDispatchState);
        var message = Assert.Single(await host.Services.GetRequiredService<IAgentCommunicationStore>()
            .ListAsync(project, 0, AgentRole.TechnicalLead, "outbox", Token));
        Assert.Equal("ReviewRequested", message.Proposal.Draft.Kind);
        Assert.Equal("LeadSoftwareEngineer", message.Proposal.Draft.RequestedRole);
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var leases = await db.InferenceLeases.Where(l => l.ProjectId == project && l.Role == AgentRole.TechnicalLead &&
            l.ReferenceId.StartsWith("collaboration-message:")).ToListAsync(Token);
        Assert.Equal(3, leases.Count);
        Assert.Equal(Sha256Hex.Of(wrapped).Value, Assert.Single(leases, l => l.Id == message.LeaseId).ResponseSha256);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Technical_lead_late_reply_cannot_publish_after_stop_or_revocation(bool cancelSession)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, run);
        var request = await DecisionRequestAsync(project, session);
        var url = DecisionUrl(project, session);
        var gate = new ScriptedChat.ReplyGate();
        host.Chat.DecisionGate = gate;
        try
        {
            var decision = await PostDecisionAsync(client, url, request);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, request with { RequestId = HexId.New() }, Token)).StatusCode);
            if (cancelSession)
            {
                using var cancelled = await client.PostAsJsonAsync(CollaborationUrl(project) + "/" + session.Id + "/cancel",
                    SessionChange(session, "CANCEL"), Token);
                cancelled.EnsureSuccessStatusCode();
            }
            else
            {
                var hash = session.Binding.PolicySha256;
                using var revoked = await client.PostAsJsonAsync($"/api/projects/{project}/engineering-delegation/revoke",
                    new { revision = session.Binding.PolicyRevision, policySha256 = hash, confirmation = "REVOKE " + hash }, Token);
                revoked.EnsureSuccessStatusCode();
            }

            gate.Release.TrySetResult();
            var finished = await WaitDecisionAsync(decision);
            Assert.Equal(cancelSession ? JobState.Cancelled : JobState.Failed, finished.State);
            Assert.Null((await ReadDecisionAsync(client, url)).MessageSequence);
            Assert.Empty(await host.Services.GetRequiredService<IAgentCommunicationStore>().ListAsync(project, 0, null, "all", Token));
        }
        finally
        {
            gate.Release.TrySetResult();
            host.Chat.DecisionGate = null;
        }
    }
}
