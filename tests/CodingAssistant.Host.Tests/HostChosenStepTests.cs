using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    /// <summary>The saved message, decision view and activity all name the host, and none of them name a model lease.</summary>
    private async Task AssertHostChoiceAsync(HttpClient client, ProjectId project, string url, string reason, string kind, string? requestedRole)
    {
        var view = await ReadDecisionAsync(client, url);
        Assert.Equal("DecisionCommitted", view.Outcome);
        Assert.Equal(reason, view.HostReason);
        Assert.False(view.RepairAuthorized);
        var message = Assert.Single(await host.Services.GetRequiredService<IAgentCommunicationStore>()
            .ListAsync(project, 0, AgentRole.TechnicalLead, "outbox", Token));
        Assert.Equal(reason, message.Proposal.HostReason);
        Assert.Equal(kind, message.Proposal.Draft.Kind);
        Assert.Equal(requestedRole, message.Proposal.Draft.RequestedRole);
        Assert.Null(message.LeaseId);
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var activity = Assert.Single(await db.ActivityEvents.Where(e => e.ProjectId == project && e.ReferenceType == "AgentCommunication").ToListAsync(Token));
        Assert.Equal("TechnicalLeadStepChosenByHost", activity.Kind);
        Assert.Equal(ActivityActor.Host, activity.Actor);
        Assert.Equal(ActivityOrigin.HostObservation, activity.Origin);
        Assert.Null(activity.Model);
        Assert.Contains(reason, activity.PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Slow_model_ends_in_a_recorded_host_choice_without_asking_again()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, run);
        var calls = host.Chat.DecisionCalls;
        host.Chat.DecisionReplies.Enqueue(ScriptedChat.NoAnswer);

        var decision = await PostDecisionAsync(client, DecisionUrl(project, session), await DecisionRequestAsync(project, session));

        Assert.Equal(JobState.Succeeded, (await WaitDecisionAsync(decision)).State);
        Assert.Equal(calls + 1, host.Chat.DecisionCalls);
        await AssertHostChoiceAsync(client, project, DecisionUrl(project, session), "ModelDidNotAnswer", "ReviewRequested", "LeadSoftwareEngineer");
    }

    [Theory]
    [InlineData(true, false, "ReviewRequested", "QaEngineer")]
    [InlineData(false, true, "ReviewRequested", "LeadSoftwareEngineer")]
    [InlineData(true, true, "CompletionRequested", null)]
    public async Task Only_allowed_step_is_taken_without_calling_the_model(bool lead, bool qa, string kind, string? requestedRole)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        if (lead)
        {
            _ = await RunLeadAsync(project, run, client);
        }

        if (qa)
        {
            _ = await RunQaAsync(project, run, client);
        }

        var session = await StartCollaborationAsync(client, project, run);
        var calls = host.Chat.DecisionCalls;
        var request = await DecisionRequestAsync(project, session);
        var url = DecisionUrl(project, session);

        var decision = await PostDecisionAsync(client, url, request);

        Assert.Equal(JobState.Succeeded, (await WaitDecisionAsync(decision)).State);
        Assert.Equal(calls, host.Chat.DecisionCalls);
        await AssertHostChoiceAsync(client, project, url, "OnlyAllowedStep", kind, requestedRole);
        Assert.Equal(requestedRole is null ? "NotRequested" : "ReviewAdmitted", (await ReadDecisionAsync(client, url)).ReviewDispatchState);
        await using (var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            // Clean reviews never produce a fix plan.
            Assert.False(await db.RepairProposals.AnyAsync(p => p.ProjectId == project, Token));
        }

        // Sending the same request again returns the saved decision.
        Assert.Equal(decision.Id, (await PostDecisionAsync(client, url, request)).Id);
    }

    [Fact]
    public async Task Rejected_replies_with_open_findings_end_in_a_fix_plan_for_the_owner_and_never_a_repair()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var review = await LeadWithFindingAsync(project, run, client);
        _ = await RunQaAsync(project, run, client);
        var session = await StartCollaborationAsync(client, project, run);
        var engineerCalls = host.Chat.EngineerCalls;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            host.Chat.DecisionReplies.Enqueue("""{"toAgent":"SoftwareEngineer","kind":"RepairRequested","summary":"Fix it now."}""");
        }

        var decision = await PostDecisionAsync(client, DecisionUrl(project, session), await DecisionRequestAsync(project, session));

        Assert.Equal(JobState.Succeeded, (await WaitDecisionAsync(decision)).State);
        await AssertHostChoiceAsync(client, project, DecisionUrl(project, session), "ModelRepliesRejected", "BlockerRaised", null);
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var plan = await db.RepairProposals.SingleAsync(p => p.ProjectId == project, Token);
        Assert.Equal(review.Id, plan.ReviewId.Value);
        Assert.Empty(plan.Decisions());
        Assert.Equal(engineerCalls, host.Chat.EngineerCalls);
    }

    [Fact]
    public async Task Store_refuses_a_host_step_the_evidence_does_not_allow()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, run);
        var gate = new ScriptedChat.ReplyGate();
        host.Chat.DecisionGate = gate;
        try
        {
            var decision = await PostDecisionAsync(client, DecisionUrl(project, session), await DecisionRequestAsync(project, session));
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
            await using (var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
            {
                var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == JobId.Parse(decision.Id), Token);
                var running = new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256);
                var store = host.Services.GetRequiredService<IAgentCommunicationStore>();
                var review = HostStep.Allowed(ReviewStanding.Needed, ReviewStanding.Clean, continuation: false)[0];
                var complete = HostStep.Allowed(ReviewStanding.Clean, ReviewStanding.Clean, continuation: false)[0];
                var repair = new HostStep("RepairRequested", "Repair now.", "SoftwareEngineer");
                Assert.Equal(ErrorCode.SourceChanged, (await Assert.ThrowsAsync<DomainException>(() =>
                    store.PublishHostStepAsync(running, complete, HostStepReasons.RepliesRejected, Token))).Error);
                Assert.Equal(ErrorCode.SourceChanged, (await Assert.ThrowsAsync<DomainException>(() =>
                    store.PublishHostStepAsync(running, repair, HostStepReasons.RepliesRejected, Token))).Error);
                // Two reviews are missing, so neither is the only step.
                Assert.Equal(ErrorCode.SourceChanged, (await Assert.ThrowsAsync<DomainException>(() =>
                    store.PublishHostStepAsync(running, review, HostStepReasons.OnlyStep, Token))).Error);
                Assert.Empty(await store.ListAsync(project, 0, null, "all", Token));
            }

            gate.Release.TrySetResult();
            Assert.Equal(JobState.Succeeded, (await WaitDecisionAsync(decision)).State);
        }
        finally
        {
            host.Chat.DecisionGate = null;
            gate.Release.TrySetResult();
        }
    }
}
