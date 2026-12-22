using System.Net;
using System.Net.Http.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class DelegatedReviewWorkflowTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    [Theory]
    [InlineData("QaEngineer", "ReviewRequested", true)]
    [InlineData("LeadSoftwareEngineer", "Recommendation", false)]
    [InlineData("SoftwareEngineer", "RepairRequested", false)]
    public async Task Decision_dispatches_only_the_structured_independent_review_recipient(string target, string kind, bool expected)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, run);
        var request = await DecisionRequestAsync(project, session);
        var original = host.Chat.DecisionReply;
        var engineerCalls = host.Chat.EngineerCalls;
        try
        {
            host.Chat.DecisionReply = System.Text.Json.JsonSerializer.Serialize(new
            {
                toAgent = "ProductOwner",
                kind,
                summary = "Review the existing evidence without changing source.",
                requestedRole = kind == "ReviewRequested" ? target :
                    kind == "RepairRequested" ? "SoftwareEngineer" : null,
            });
            var decision = await PostDecisionAsync(client, DecisionUrl(project, session), request);
            Assert.Equal(JobState.Succeeded, (await WaitDecisionAsync(decision)).State);
            var store = host.Services.GetRequiredService<IDelegatedReviewStore>();
            var entries = await store.ListAsync(project, session.Id, Token);
            if (expected)
            {
                var entry = Assert.Single(entries);
                Assert.Equal(target, entry.Reviewer);
                var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(entry.ReviewId), Token)
                    .WaitAsync(TestLimits.Stuck, Token);
                Assert.Equal(JobState.Succeeded, finished.State);
                Assert.Equal("Reviewed", Assert.Single(await store.ListAsync(project, session.Id, Token)).ReviewState);
            }
            else
            {
                Assert.Empty(entries);
                Assert.Equal("NotRequested", (await ReadDecisionAsync(client, DecisionUrl(project, session))).ReviewDispatchState);
                using var denied = await client.PostAsync(DecisionUrl(project, session) + "/" + decision.Id + "/review", null, Token);
                Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
            }

            Assert.Equal(engineerCalls, host.Chat.EngineerCalls);
        }
        finally
        {
            host.Chat.DecisionReply = original;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Independent_review_late_reply_cannot_commit_after_session_stop_or_revocation(bool cancelSession)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, run);
        var request = await DecisionRequestAsync(project, session);
        var gate = new ScriptedChat.ReplyGate();
        host.Chat.DelegatedReviewGate = gate;
        try
        {
            var decision = await PostDecisionAsync(client, DecisionUrl(project, session), request);
            Assert.Equal(JobState.Succeeded, (await WaitDecisionAsync(decision)).State);
            await gate.Entered.Task.WaitAsync(TestLimits.Stuck, Token);
            var store = host.Services.GetRequiredService<IDelegatedReviewStore>();
            var dispatched = Assert.Single(await store.ListAsync(project, session.Id, Token));
            if (cancelSession)
            {
                using var stopped = await client.PostAsJsonAsync(CollaborationUrl(project) + "/" + session.Id + "/cancel",
                    SessionChange(session, "CANCEL"), Token);
                stopped.EnsureSuccessStatusCode();
            }
            else
            {
                var hash = session.Binding.PolicySha256;
                using var revoked = await client.PostAsJsonAsync($"/api/projects/{project}/engineering-delegation/revoke",
                    new { revision = session.Binding.PolicyRevision, policySha256 = hash, confirmation = "REVOKE " + hash }, Token);
                revoked.EnsureSuccessStatusCode();
            }

            gate.Release.TrySetResult();
            var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(dispatched.ReviewId), Token)
                .WaitAsync(TestLimits.Stuck, Token);
            Assert.Equal(cancelSession ? JobState.Cancelled : JobState.Failed, finished.State);
            var readback = Assert.Single(await store.ListAsync(project, session.Id, Token));
            Assert.Equal(cancelSession ? "Cancelled" : "Failed", readback.ReviewState);
            Assert.False(readback.Verified);
            var review = await host.Services.GetRequiredService<CodingAssistant.Application.Review.ILeadReviewStore>()
                .GetAsync(project, JobId.Parse(dispatched.ReviewId), Token);
            Assert.Empty(review.Reports);
        }
        finally
        {
            gate.Release.TrySetResult();
            host.Chat.DelegatedReviewGate = null;
        }
    }
}
