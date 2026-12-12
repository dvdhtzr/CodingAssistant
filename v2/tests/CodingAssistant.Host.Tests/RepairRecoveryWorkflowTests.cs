using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static string RecoveryUrl(ProjectId project, string proposalId) =>
        $"/api/projects/{project}/repair-proposals/{proposalId}/recovery";

    private static async Task<JsonElement> ReadRecoveryAsync(HttpClient client, ProjectId project, string proposalId)
    {
        using var response = await client.GetAsync(RecoveryUrl(project, proposalId), Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"Recovery readback failed ({(int)response.StatusCode}): {body}");
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static object AlternateRepairRequest(RepairProposalView proposal, params string[] paths) =>
        new { proposalId = proposal.Id, proposalSha256 = proposal.ProposalSha256, paths, ownerAuthorized = true, strategy = "Alternate" };

    [Fact]
    public async Task Recovery_of_a_proposal_without_any_cycle_is_empty_and_scoped_to_its_defect_path()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var classified = await ClassifiedProposalAsync(project, run, client);

        var history = await ReadRecoveryAsync(client, project, classified.Id);

        Assert.Empty(history.GetProperty("outcomes").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, history.GetProperty("latestRunId").ValueKind);
        Assert.Equal(JsonValueKind.Null, history.GetProperty("latestSourceSha256").ValueKind);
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
        var originalRecheck = host.Chat.LeadRecheckReply;
        try
        {
            host.Chat.EngineerReply = ScopedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
            // Recheck completion can enqueue the child review before this test regains control.
            host.Chat.LeadReply = RepairLeadFinding;
            host.Chat.LeadRecheckReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
            await RecheckToCompletionAsync(project, cycleId, client);

            var history = await ReadRecoveryAsync(client, project, classified.Id);

            Assert.Equal(["NoProgress"], history.GetProperty("outcomes").EnumerateArray().Select(o => o.GetString()!));
            Assert.False(history.GetProperty("alternateStrategyUsed").GetBoolean());
            Assert.Equal("ChangeStrategy", history.GetProperty("decision").GetProperty("action").GetString());

            Assert.Equal(admitted.GetProperty("runId").GetString(), history.GetProperty("latestRunId").GetString());
            var childView = await client.GetFromJsonAsync<JsonElement>(RepairUrl(project) + "/" + cycleId, Token);
            Assert.Equal(childView.GetProperty("sourceSha256").GetString(), history.GetProperty("latestSourceSha256").GetString());

            var childReview = await host.Services.GetRequiredService<ILeadReviewStore>().LatestAsync(project, Token);
            Assert.NotNull(childReview);
            var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(childReview.Id), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(JobState.Succeeded, finished.State);
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadReply = originalLead;
            host.Chat.LeadRecheckReply = originalRecheck;
        }
    }


    [Fact]
    public async Task Alternate_cycle_is_admitted_from_the_child_proposal_and_marked_on_the_lineage()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithFindingAsync(project, run, client);
        var classified = await ClassifiedProposalAsync(project, run, client);
        var reviews = host.Services.GetRequiredService<ILeadReviewStore>();
        var jobs = host.Services.GetRequiredService<JobRunner>();

        var originalEngineer = host.Chat.EngineerReply;
        var originalLead = host.Chat.LeadReply;
        var originalRecheck = host.Chat.LeadRecheckReply;
        try
        {
            host.Chat.EngineerReply = ScopedRepairReply;
            var first = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var firstCycle = first.GetProperty("id").GetString()!;
            var childRun = first.GetProperty("runId").GetString()!;
            await jobs.WaitAsync(JobId.Parse(firstCycle), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
            host.Chat.LeadReply = RepairLeadFinding;
            host.Chat.LeadRecheckReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
            await RecheckToCompletionAsync(project, firstCycle, client);

            var childReview = await reviews.LatestAsync(project, Token);
            Assert.Equal(childRun, childReview!.RunId);
            await jobs.WaitAsync(JobId.Parse(childReview.Id), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
            var childProposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, childReview.Id));
            var triaged = await client.PostAsJsonAsync(ProposalUrl(project) + "/" + childProposal.Id + "/triage",
                ClassifyRequest(childProposal), Token);
            triaged.EnsureSuccessStatusCode();
            var childClassified = (await triaged.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;

            var alternate = await AdmitRepairAsync(project, client, AlternateRepairRequest(childClassified, "index.html"));
            var history = await ReadRecoveryAsync(client, project, classified.Id);

            Assert.Equal(childRun, alternate.GetProperty("parentRunId").GetString());
            Assert.True(history.GetProperty("alternateStrategyUsed").GetBoolean());
            Assert.Equal(["NoProgress"], history.GetProperty("outcomes").EnumerateArray().Select(o => o.GetString()!));
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadReply = originalLead;
            host.Chat.LeadRecheckReply = originalRecheck;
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
    public async Task Repeated_no_progress_after_the_strategy_change_escalates_with_its_reason_in_the_readback()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithFindingAsync(project, run, client);
        var classified = await ClassifiedProposalAsync(project, run, client);
        var reviews = host.Services.GetRequiredService<ILeadReviewStore>();
        var jobs = host.Services.GetRequiredService<JobRunner>();

        var originalEngineer = host.Chat.EngineerReply;
        var originalLead = host.Chat.LeadReply;
        var originalRecheck = host.Chat.LeadRecheckReply;
        try
        {
            host.Chat.EngineerReply = ScopedRepairReply;
            var first = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var firstCycle = first.GetProperty("id").GetString()!;
            var childRun = first.GetProperty("runId").GetString()!;
            await jobs.WaitAsync(JobId.Parse(firstCycle), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
            host.Chat.LeadReply = RepairLeadFinding;
            host.Chat.LeadRecheckReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
            await RecheckToCompletionAsync(project, firstCycle, client);

            var childReview = await reviews.LatestAsync(project, Token);
            Assert.Equal(childRun, childReview!.RunId);
            await jobs.WaitAsync(JobId.Parse(childReview.Id), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
            var childProposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, childReview.Id));
            var triaged = await client.PostAsJsonAsync(ProposalUrl(project) + "/" + childProposal.Id + "/triage",
                ClassifyRequest(childProposal), Token);
            triaged.EnsureSuccessStatusCode();
            var childClassified = (await triaged.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;

            // The first repair already wrote the scripted content, so the alternate repair needs its own content. It keeps
            // the cited heading, so the excerpt gate reports the finding still present and the cycle makes no progress.
            host.Chat.EngineerReply = """
                {"summary":"Second repair of the notes listing.","files":[{"path":"index.html","purpose":"Browser entry point",
                 "content":"<!doctype html><html><body><h1>Notes</h1><p>Second repair</p></body></html>"}],
                 "verificationNotes":["Open the page and confirm the listing."]}
                """;
            var alternate = await AdmitRepairAsync(project, client, AlternateRepairRequest(childClassified, "index.html"));
            var alternateCycle = alternate.GetProperty("id").GetString()!;
            await jobs.WaitAsync(JobId.Parse(alternateCycle), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
            var alternateView = await client.GetFromJsonAsync<JsonElement>(RepairUrl(project) + "/" + alternateCycle, Token);
            Assert.Null(alternateView.GetProperty("errorCode").GetString());
            Assert.Equal("Succeeded", alternateView.GetProperty("jobState").GetString());
            host.Chat.LeadRecheckReply = RecheckAddressedReply.Replace("{REVIEW}", childClassified.Snapshot.ReviewId, StringComparison.Ordinal);
            await RecheckToCompletionAsync(project, alternateCycle, client);

            var history = await ReadRecoveryAsync(client, project, classified.Id);
            Assert.True(history.GetProperty("alternateStrategyUsed").GetBoolean());
            Assert.Equal(["NoProgress", "NoProgress"], history.GetProperty("outcomes").EnumerateArray().Select(o => o.GetString()!));
            var decision = history.GetProperty("decision");
            Assert.Equal("Escalate", decision.GetProperty("action").GetString());
            Assert.Equal("NoProgressAfterStrategyChange", decision.GetProperty("reason").GetString());
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadReply = originalLead;
            host.Chat.LeadRecheckReply = originalRecheck;
        }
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

    [Fact]
    public async Task Recovery_after_no_progress_starts_one_child_lead_review_and_then_the_child_proposal()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithFindingAsync(project, run, client);
        var classified = await ClassifiedProposalAsync(project, run, client);
        var recovery = host.Services.GetRequiredService<RepairRecoveryService>();
        var reviews = host.Services.GetRequiredService<ILeadReviewStore>();
        var proposals = host.Services.GetRequiredService<RepairProposalService>();
        var jobs = host.Services.GetRequiredService<JobRunner>();

        var originalEngineer = host.Chat.EngineerReply;
        var originalLead = host.Chat.LeadReply;
        var originalRecheck = host.Chat.LeadRecheckReply;
        try
        {
            host.Chat.EngineerReply = ScopedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            var childRun = admitted.GetProperty("runId").GetString()!;
            await jobs.WaitAsync(JobId.Parse(cycleId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
            // Recheck completion can enqueue the child review before this test regains control.
            host.Chat.LeadReply = RepairLeadFinding;
            host.Chat.LeadRecheckReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
            await RecheckToCompletionAsync(project, cycleId, client);

            var first = await recovery.RecoverAsync(project, classified.Id, Token);
            var review = await reviews.LatestAsync(project, Token);
            Assert.Equal(RepairRecoveryAction.ChangeStrategy, first.Action);
            Assert.Equal(childRun, review!.RunId);

            await recovery.RecoverAsync(project, classified.Id, Token);
            Assert.Equal(review.Id, (await reviews.LatestAsync(project, Token))!.Id);

            await jobs.WaitAsync(JobId.Parse(review.Id), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
            await recovery.RecoverAsync(project, classified.Id, Token);
            var child = await proposals.LatestAsync(project, Token);
            Assert.Equal(childRun, child!.Snapshot.RunId);
            Assert.Equal(review.Id, child.Snapshot.ReviewId);
            Assert.Equal(review.Id, (await reviews.LatestAsync(project, Token))!.Id);
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadReply = originalLead;
            host.Chat.LeadRecheckReply = originalRecheck;
        }
    }

    [Fact]
    public async Task Completed_recheck_starts_the_child_review_without_a_manual_recovery_call()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithFindingAsync(project, run, client);
        var classified = await ClassifiedProposalAsync(project, run, client);
        var reviews = host.Services.GetRequiredService<ILeadReviewStore>();

        var originalEngineer = host.Chat.EngineerReply;
        var originalLead = host.Chat.LeadReply;
        var originalRecheck = host.Chat.LeadRecheckReply;
        try
        {
            host.Chat.EngineerReply = ScopedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            var childRun = admitted.GetProperty("runId").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
            // Recheck completion can enqueue the child review before this test regains control.
            host.Chat.LeadReply = RepairLeadFinding;
            host.Chat.LeadRecheckReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
            await RecheckToCompletionAsync(project, cycleId, client);

            var review = await reviews.LatestAsync(project, Token);
            Assert.Equal(childRun, review!.RunId);
            var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(review.Id), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(JobState.Succeeded, finished.State);
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadReply = originalLead;
            host.Chat.LeadRecheckReply = originalRecheck;
        }
    }

    [Fact]
    public async Task Completed_child_review_creates_the_child_proposal_without_a_manual_call()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithFindingAsync(project, run, client);
        var classified = await ClassifiedProposalAsync(project, run, client);
        var reviews = host.Services.GetRequiredService<ILeadReviewStore>();
        var proposals = host.Services.GetRequiredService<RepairProposalService>();
        var jobs = host.Services.GetRequiredService<JobRunner>();

        var originalEngineer = host.Chat.EngineerReply;
        var originalLead = host.Chat.LeadReply;
        var originalRecheck = host.Chat.LeadRecheckReply;
        try
        {
            host.Chat.EngineerReply = ScopedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            var childRun = admitted.GetProperty("runId").GetString()!;
            await jobs.WaitAsync(JobId.Parse(cycleId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
            host.Chat.LeadReply = RepairLeadFinding;
            host.Chat.LeadRecheckReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId, StringComparison.Ordinal);
            await RecheckToCompletionAsync(project, cycleId, client);

            var childReview = await reviews.LatestAsync(project, Token);
            Assert.Equal(childRun, childReview!.RunId);
            await jobs.WaitAsync(JobId.Parse(childReview.Id), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

            var child = await proposals.LatestAsync(project, Token);
            Assert.Equal(childRun, child!.Snapshot.RunId);
            Assert.Equal(childReview.Id, child.Snapshot.ReviewId);
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadReply = originalLead;
            host.Chat.LeadRecheckReply = originalRecheck;
        }
    }

    [Fact]
    public async Task Unable_to_determine_keeps_the_original_blocking_concern_unresolved()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var classified = await ClassifiedProposalAsync(project, run, client);
        var originalEngineer = host.Chat.EngineerReply;
        var originalLead = host.Chat.LeadReply;
        var originalRecheck = host.Chat.LeadRecheckReply;
        try
        {
            host.Chat.EngineerReply = ExcerptRemovedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            host.Chat.LeadReply = """
                {"disposition":"Approved","summary":"Static review found no additional concern.","findings":[]}
                """;
            host.Chat.LeadRecheckReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId,
                StringComparison.Ordinal).Replace("Addressed", "UnableToDetermine", StringComparison.Ordinal);
            var recheck = await RecheckToCompletionAsync(project, cycleId, client);
            var finding = Assert.Single(recheck.GetProperty("findings").EnumerateArray());
            Assert.Equal("Passed", finding.GetProperty("gate").GetString());
            Assert.Equal("UnableToDetermine", finding.GetProperty("verdict").GetString());
            Assert.Equal("Open", finding.GetProperty("state").GetString());

            var history = await ReadRecoveryAsync(client, project, classified.Id);
            Assert.Equal(["NoProgress"], history.GetProperty("outcomes").EnumerateArray().Select(o => o.GetString()!));
            Assert.Equal(["index.html"], history.GetProperty("groundedFindingPaths").EnumerateArray().Select(p => p.GetString()!));
            Assert.Equal("ChangeStrategy", history.GetProperty("decision").GetProperty("action").GetString());
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadReply = originalLead;
            host.Chat.LeadRecheckReply = originalRecheck;
        }
    }

    [Fact]
    public async Task New_grounded_child_review_concern_on_the_same_path_prevents_progress()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var classified = await ClassifiedProposalAsync(project, run, client);
        var originalEngineer = host.Chat.EngineerReply;
        var originalRecheck = host.Chat.LeadRecheckReply;
        try
        {
            host.Chat.EngineerReply = ExcerptRemovedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            var childRun = admitted.GetProperty("runId").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            host.Chat.LeadRecheckReply = RecheckAddressedReply.Replace("{REVIEW}", classified.Snapshot.ReviewId,
                StringComparison.Ordinal);
            await RecheckToCompletionAsync(project, cycleId, client);

            var before = await ReadRecoveryAsync(client, project, classified.Id);
            Assert.Equal(["Progress"], before.GetProperty("outcomes").EnumerateArray().Select(o => o.GetString()!));
            Assert.Empty(before.GetProperty("groundedFindingPaths").EnumerateArray());

            await LeadWithFindingsAsync(project, childRun, client, FindingsJson(["<h2>Saved notes</h2>"]));
            var after = await ReadRecoveryAsync(client, project, classified.Id);
            Assert.Equal(["NoProgress"], after.GetProperty("outcomes").EnumerateArray().Select(o => o.GetString()!));
            Assert.Equal(["index.html"], after.GetProperty("groundedFindingPaths").EnumerateArray().Select(p => p.GetString()!));
            Assert.Equal("ChangeStrategy", after.GetProperty("decision").GetProperty("action").GetString());
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadRecheckReply = originalRecheck;
        }
    }

    [Fact]
    public async Task Failed_recheck_is_not_reported_as_an_inflight_cycle()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var classified = await ClassifiedProposalAsync(project, run, client);
        var originalEngineer = host.Chat.EngineerReply;
        var originalRecheck = host.Chat.LeadRecheckReply;
        try
        {
            host.Chat.EngineerReply = ExcerptRemovedRepairReply;
            var admitted = await AdmitRepairAsync(project, client, RepairRequest(classified, "index.html"));
            var cycleId = admitted.GetProperty("id").GetString()!;
            await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(cycleId), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            host.Chat.LeadRecheckReply = "invalid recheck response";
            var recheck = await RecheckToCompletionAsync(project, cycleId, client);
            Assert.Equal("Failed", recheck.GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, recheck.GetProperty("findings").ValueKind);

            var history = await ReadRecoveryAsync(client, project, classified.Id);
            AssertStoppedRecovery(history, "RepairRecheckUnsuccessful", "Failed");
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadRecheckReply = originalRecheck;
        }
    }

    private static void AssertStoppedRecovery(JsonElement history, string reason, string state)
    {
        Assert.False(history.GetProperty("cycleInFlight").GetBoolean());
        Assert.Equal(["NoProgress"], history.GetProperty("outcomes").EnumerateArray().Select(o => o.GetString()!));
        Assert.Equal(["index.html"], history.GetProperty("groundedFindingPaths").EnumerateArray().Select(p => p.GetString()!));
        Assert.Equal("Escalate", history.GetProperty("decision").GetProperty("action").GetString());
        Assert.Equal(reason, history.GetProperty("decision").GetProperty("reason").GetString());
        Assert.Equal(reason, history.GetProperty("stopped").GetProperty("reason").GetString());
        Assert.Equal(state, history.GetProperty("stopped").GetProperty("jobState").GetString());
    }

    private static readonly string[] ProductiveExcerpts = ["<h1>Notes</h1>", "<body>", "<html>", "<!doctype html>"];

    private static string FindingsJson(IReadOnlyList<string> excerpts) => JsonSerializer.Serialize(new
    {
        disposition = "ChangesRequested",
        summary = "Static concerns about the notes entry page.",
        findings = excerpts.Select(excerpt => new
        {
            severity = "Major",
            category = "Correctness",
            path = "index.html",
            line = 1,
            evidence = excerpt,
            impact = "The page may not list saved notes.",
            resolution = "Inspect the listing logic.",
            verification = "Check rendering of a saved note.",
        }),
    });

    private static string RepairReplyJson(string content) => JsonSerializer.Serialize(new
    {
        summary = "Repairs the cited construct of the notes entry page.",
        files = new[] { new { path = "index.html", purpose = "Browser entry point", content } },
        verificationNotes = new[] { "Open the page and confirm the listing." },
    });

    private static string AddressedVerdictsJson(string reviewId, int count) => JsonSerializer.Serialize(new
    {
        verdicts = Enumerable.Range(0, count).Select(index => new
        {
            reviewId,
            findingIndex = index,
            verdict = "Addressed",
            rationale = "The cited construct was removed from the repaired file.",
        }),
    });

    private async Task<LeadReviewView> LeadWithFindingsAsync(ProjectId project, string run, HttpClient client, string reply)
    {
        var original = host.Chat.LeadReply;
        try
        {
            host.Chat.LeadReply = reply;
            return await RunLeadAsync(project, run, client);
        }
        finally
        {
            host.Chat.LeadReply = original;
        }
    }

    private async Task<RepairProposalView> ClassifyAllAsync(ProjectId project, HttpClient client, RepairProposalView proposal, int count)
    {
        var current = proposal;
        for (var index = 0; index < count; index++)
        {
            var request = new ClassifyRepairFindingRequest(current.ProposalSha256, current.Revision, "index.html", index,
                "ImplementationDefect", "Inspect the exact cited source construct.");
            using var response = await client.PostAsJsonAsync(ProposalUrl(project) + "/" + current.Id + "/triage", request, Token);
            response.EnsureSuccessStatusCode();
            current = (await response.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;
        }

        return current;
    }

    [Fact]
    public async Task Productive_repair_proceeds_through_four_cycles_and_recovery_stays_on_continue()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var jobs = host.Services.GetRequiredService<JobRunner>();
        string[] engineerReplies =
        [
            "<!doctype html><html><body></body></html>",
            "<!doctype html><html></html>",
            "<!doctype html><p>Saved notes</p>",
            "<p>Saved notes</p>",
        ];

        var originalEngineer = host.Chat.EngineerReply;
        var originalLead = host.Chat.LeadReply;
        var originalRecheck = host.Chat.LeadRecheckReply;
        try
        {
            var lead = await LeadWithFindingsAsync(project, run, client, FindingsJson(ProductiveExcerpts));
            var original = await ClassifyAllAsync(project, client,
                await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, lead.Id)), ProductiveExcerpts.Length);

            var proposal = original;
            var parentRun = run;
            var remaining = ProductiveExcerpts;
            for (var cycle = 0; cycle < engineerReplies.Length; cycle++)
            {
                host.Chat.EngineerReply = RepairReplyJson(engineerReplies[cycle]);
                var admitted = await AdmitRepairAsync(project, client, RepairRequest(proposal, "index.html"));
                var cycleId = admitted.GetProperty("id").GetString()!;
                var childRun = admitted.GetProperty("runId").GetString()!;
                Assert.Equal(parentRun, admitted.GetProperty("parentRunId").GetString());
                var finished = await jobs.WaitAsync(JobId.Parse(cycleId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
                Assert.True(finished.State == JobState.Succeeded, $"cycle {cycle} ended {finished.State}");

                host.Chat.LeadRecheckReply = AddressedVerdictsJson(proposal.Snapshot.ReviewId, 1);
                await RecheckToCompletionAsync(project, cycleId, client);

                var history = await ReadRecoveryAsync(client, project, original.Id);
                Assert.Equal(cycle + 1, history.GetProperty("outcomes").GetArrayLength());
                Assert.Equal("Continue", history.GetProperty("decision").GetProperty("action").GetString());

                if (cycle == engineerReplies.Length - 1)
                {
                    break;
                }

                remaining = remaining[1..];
                var next = await LeadWithFindingsAsync(project, childRun, client, FindingsJson(remaining));
                proposal = await ClassifyAllAsync(project, client,
                    await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, next.Id)), remaining.Length);
                parentRun = childRun;
            }

            var final = await ReadRecoveryAsync(client, project, original.Id);
            Assert.Equal(engineerReplies.Length, final.GetProperty("outcomes").GetArrayLength());
            Assert.All(final.GetProperty("outcomes").EnumerateArray(), outcome => Assert.Equal("Progress", outcome.GetString()));
            Assert.False(final.GetProperty("alternateStrategyUsed").GetBoolean());
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadReply = originalLead;
            host.Chat.LeadRecheckReply = originalRecheck;
        }
    }
}
