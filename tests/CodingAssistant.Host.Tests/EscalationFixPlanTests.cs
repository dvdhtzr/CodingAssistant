using System.Net.Http.Json;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class EscalationFixPlanTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    private const string EscalationReply =
        """{"toAgent":"ProductOwner","kind":"BlockerRaised","summary":"The saved findings need the owner."}""";

    /// <summary>Runs one Technical Lead escalation and returns the project's saved fix plans.</summary>
    private async Task<IReadOnlyList<CodingAssistant.Domain.Review.RepairProposal>> EscalateAsync(ProjectId project, string run, HttpClient client)
    {
        var session = await StartCollaborationAsync(client, project, run);
        host.Chat.DecisionReplies.Enqueue(EscalationReply);
        var decision = await PostDecisionAsync(client, DecisionUrl(project, session), await DecisionRequestAsync(project, session));
        Assert.Equal(JobState.Succeeded, (await WaitDecisionAsync(decision)).State);
        // The model wrote this escalation. An unused reply would leak into the next test.
        Assert.Empty(host.Chat.DecisionReplies);
        Assert.Equal("DecisionCommitted", (await ReadDecisionAsync(client, DecisionUrl(project, session))).Outcome);
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        return await db.RepairProposals.AsNoTracking().Where(p => p.ProjectId == project).ToListAsync(Token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Escalation_with_findings_saves_one_fix_plan_that_waits_for_the_owner(bool lead)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var review = lead ? (await LeadWithFindingAsync(project, run, client)).Id : (await QaWithFindingAsync(project, run, client)).Id;
        var engineerCalls = host.Chat.EngineerCalls;

        var plan = Assert.Single(await EscalateAsync(project, run, client));

        Assert.Equal(review, plan.ReviewId.Value);
        Assert.Empty(plan.Decisions());
        Assert.Empty(plan.CandidatePaths());
        var view = (await client.GetFromJsonAsync<RepairProposalView>(ProposalUrl(project) + "/" + plan.Id + "/triage", Token))!;
        Assert.True(view.Current);
        Assert.False(view.SourceWriteAuthorized);
        Assert.Equal(engineerCalls, host.Chat.EngineerCalls);

        await using (var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            var saved = Assert.Single(await db.ActivityEvents.Where(e => e.ProjectId == project && e.Kind == "EscalationFixPlanSaved").ToListAsync(Token));
            Assert.Equal(ActivityActor.Host, saved.Actor);
            Assert.Equal(ActivityActor.HumanOwner, saved.ToActor);
            Assert.Equal(plan.Id, saved.ReferenceId);
        }

        // An unclassified plan cannot start a repair, even when a request claims the owner's approval.
        using var refused = await client.PostAsJsonAsync(RepairUrl(project), RepairRequest(view, "index.html"), Token);
        Assert.False(refused.IsSuccessStatusCode);
        Assert.Equal(engineerCalls, host.Chat.EngineerCalls);

        // Asking for a plan of the same review by hand returns the saved one.
        var same = await ProposeRepairAsync(project, client, lead
            ? new CreateRepairProposalRequest(null, review) : new CreateRepairProposalRequest(review, null));
        Assert.Equal(plan.Id, same.Id);
    }

    [Fact]
    public async Task Escalation_keeps_an_existing_plan_and_never_invents_one_without_findings()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var classified = await ClassifiedProposalAsync(project, run, client);
        _ = await QaWithFindingAsync(project, run, client);
        var kept = Assert.Single(await EscalateAsync(project, run, client));
        Assert.Equal(classified.Id, kept.Id);
        Assert.Equal(classified.TriageSha256, kept.TriageSha256);

        var (unreviewed, unreviewedRun, _) = await SeedAsync();
        Assert.Empty(await EscalateAsync(unreviewed, unreviewedRun, client));
    }
}
