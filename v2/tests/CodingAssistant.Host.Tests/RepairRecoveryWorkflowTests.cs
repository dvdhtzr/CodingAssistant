using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static string RecoveryUrl(ProjectId project, string proposalId) =>
        $"/api/projects/{project}/repair-proposals/{proposalId}/recovery";

    private static object AlternateRepairRequest(RepairProposalView proposal, params string[] paths) =>
        new { proposalId = proposal.Id, proposalSha256 = proposal.ProposalSha256, paths, ownerAuthorized = true, strategy = "Alternate" };

    [Fact]
    public async Task Recovery_of_a_proposal_without_any_cycle_is_empty_and_scoped_to_its_defect_path()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var classified = await ClassifiedProposalAsync(project, run, client);

        var history = await client.GetFromJsonAsync<JsonElement>(RecoveryUrl(project, classified.Id), Token);

        Assert.Empty(history.GetProperty("outcomes").EnumerateArray());
        Assert.False(history.GetProperty("alternateStrategyUsed").GetBoolean());
        Assert.Equal(["index.html"], history.GetProperty("groundedFindingPaths").EnumerateArray().Select(p => p.GetString()!));
    }

    [Fact]
    public async Task Recovery_after_a_cycle_whose_finding_stays_open_is_no_progress_and_changes_strategy()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithFindingAsync(project, run, client);
        var classified = await ClassifiedProposalAsync(project, run, client);

        var originalEngineer = host.Chat.EngineerReply;
        var originalLead = host.Chat.LeadReply;
        try
        {
            host.Chat.EngineerReply = ScopedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
            host.Chat.LeadReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
            await RecheckToCompletionAsync(project, cycleId, client);

            var history = await client.GetFromJsonAsync<JsonElement>(RecoveryUrl(project, classified.Id), Token);

            Assert.Equal(["NoProgress"], history.GetProperty("outcomes").EnumerateArray().Select(o => o.GetString()!));
            Assert.False(history.GetProperty("alternateStrategyUsed").GetBoolean());
            Assert.Equal("ChangeStrategy", history.GetProperty("decision").GetProperty("action").GetString());
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadReply = originalLead;
        }
    }

    [Fact]
    public async Task Alternate_cycle_is_admitted_from_the_child_proposal_and_marked_on_the_lineage()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithFindingAsync(project, run, client);
        var classified = await ClassifiedProposalAsync(project, run, client);

        var originalEngineer = host.Chat.EngineerReply;
        var originalLead = host.Chat.LeadReply;
        try
        {
            host.Chat.EngineerReply = ScopedRepairReply;
            var first = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var firstCycle = first.GetProperty("id").GetString()!;
            var childRun = first.GetProperty("runId").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(firstCycle), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
            host.Chat.LeadReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
            await RecheckToCompletionAsync(project, firstCycle, client);

            var childClassified = await ClassifiedProposalAsync(project, childRun, client);
            var alternate = await AdmitRepairAsync(project, client, AlternateRepairRequest(childClassified, "index.html"));
            var history = await client.GetFromJsonAsync<JsonElement>(RecoveryUrl(project, classified.Id), Token);

            Assert.Equal(childRun, alternate.GetProperty("parentRunId").GetString());
            Assert.True(history.GetProperty("alternateStrategyUsed").GetBoolean());
            Assert.Equal(["NoProgress"], history.GetProperty("outcomes").EnumerateArray().Select(o => o.GetString()!));
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadReply = originalLead;
        }
    }

    [Fact]
    public async Task Alternate_cycle_from_the_superseded_original_proposal_is_refused_as_stale()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithFindingAsync(project, run, client);
        var classified = await ClassifiedProposalAsync(project, run, client);

        var originalEngineer = host.Chat.EngineerReply;
        try
        {
            host.Chat.EngineerReply = ScopedRepairReply;
            var first = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(first.GetProperty("id").GetString()!), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);

            using var response = await client.PostAsJsonAsync(RepairUrl(project), AlternateRepairRequest(classified, "index.html"), Token);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("STALE_SOURCE_RUN", await ProjectEndpointTests.ErrorOf(response));
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
        }
    }

    [Fact]
    public async Task Unknown_repair_strategy_is_refused_as_invalid_input()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var classified = await ClassifiedProposalAsync(project, run, client);

        var request = new { proposalId = classified.Id, proposalSha256 = classified.ProposalSha256, paths = new[] { "index.html" }, ownerAuthorized = true, strategy = "Random" };
        using var response = await client.PostAsJsonAsync(RepairUrl(project), request, Token);

        await PlanningEndpointTests.Refused(response, HttpStatusCode.BadRequest, "INVALID_INPUT");
    }

    [Fact]
    public async Task Anonymous_recovery_readback_is_refused()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var classified = await ClassifiedProposalAsync(project, run, client);
        using var anonymous = host.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(RecoveryUrl(project, classified.Id), Token)).StatusCode);
    }
}
