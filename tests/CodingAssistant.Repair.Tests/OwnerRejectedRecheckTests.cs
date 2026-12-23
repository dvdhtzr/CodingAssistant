using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

/// <summary>
/// Findings the owner classified as something other than a defect, through the real handler, store and
/// recovery history. Only the model replies are scripted.
/// </summary>
public sealed class OwnerRejectedRecheckTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    private const string Defect = "ImplementationDefect";

    private static readonly string[] Categories =
        ["Correctness", "Maintainability", "Security", "Architecture", "Correctness"];

    // One finding per classification, all citing the heading that the scripted repair removes.
    private static string Findings(int count) => JsonSerializer.Serialize(new
    {
        disposition = "ChangesRequested",
        summary = "Static concerns about the notes entry page.",
        findings = Enumerable.Range(0, count).Select(i => new
        {
            severity = "Major",
            category = Categories[i],
            path = "index.html",
            line = 1,
            evidence = "<h1>Notes</h1>",
            impact = $"The page may not list saved notes, reason {i}.",
            resolution = "Inspect the listing logic.",
            verification = "Check rendering of a saved note.",
        }),
    });

    private async Task<RepairProposalView> ClassifyAllAsync(HttpClient client, ProjectId project, RepairProposalView proposal,
        Func<RepairFinding, string> classification)
    {
        foreach (var finding in proposal.Snapshot.Findings)
        {
            using var response = await client.PostAsJsonAsync(ProposalUrl(project) + "/" + proposal.Id + "/triage",
                new ClassifyRepairFindingRequest(proposal.ProposalSha256, proposal.Revision, finding.Reference.Path,
                    finding.Reference.FindingIndex, classification(finding), "Inspect the exact cited source construct."), Token);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Token));
            proposal = (await response.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;
        }

        return proposal;
    }

    private async Task<JobState> WaitAsync(string job) =>
        (await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(job), Token)
            .WaitAsync(TestLimits.Stuck, Token)).State;

    private static string Verdicts(string review, params int[] indices) => JsonSerializer.Serialize(new
    {
        verdicts = indices.Select(i => new
        {
            reviewId = review,
            findingIndex = i,
            verdict = "Addressed",
            rationale = "The cited heading is gone and saved notes are listed.",
        }),
    });

    /// <summary>Repairs index.html so that the cited heading is gone, rechecks it and returns the saved recheck.</summary>
    private async Task<(string ChildRun, JsonElement Recheck)> RepairAndRecheckAsync(HttpClient client, ProjectId project,
        RepairProposalView proposal, params int[] defects)
    {
        var engineer = host.Chat.EngineerReply;
        var recheckReply = host.Chat.LeadRecheckReply;
        try
        {
            host.Chat.EngineerReply = ExcerptRemovedRepairReply;
            var cycle = await AdmitRepairAsync(project, client, RepairRequest(proposal, "index.html"));
            Assert.Equal(JobState.Succeeded, await WaitAsync(Field(cycle, "id")));
            host.Chat.LeadRecheckReply = Verdicts(proposal.Snapshot.ReviewId, defects);
            return (Field(cycle, "runId"), await RecheckToCompletionAsync(project, Field(cycle, "id"), client));
        }
        finally
        {
            host.Chat.EngineerReply = engineer;
            host.Chat.LeadRecheckReply = recheckReply;
        }
    }

    private static async Task<JsonElement> HistoryAsync(HttpClient client, ProjectId project, string proposal) =>
        await client.GetFromJsonAsync<JsonElement>(RecoveryUrl(project, proposal), Token);

    private static void RequireContinues(JsonElement history)
    {
        Assert.Equal(["Progress"], history.GetProperty("outcomes").EnumerateArray().Select(o => o.GetString()!));
        Assert.Equal(JsonValueKind.Null, history.GetProperty("stopped").ValueKind);
        Assert.Equal("Continue", history.GetProperty("decision").GetProperty("action").GetString());
    }

    [Theory]
    [InlineData(Defect)]
    [InlineData("NeedsVerification")]
    [InlineData("SpecificationAmbiguity")]
    [InlineData("PlanChangeRequired")]
    [InlineData("NonBlockingImprovement")]
    public async Task Recheck_is_saved_for_a_defect_next_to_each_other_classification(string second)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var lead = await LeadWithFindingAsync(project, run, client, Findings(2));
        var proposal = await ClassifyAllAsync(client, project,
            await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, lead.Id)),
            f => f.Reference.FindingIndex == 0 ? Defect : second);

        var (_, recheck) = await RepairAndRecheckAsync(client, project, proposal, second == Defect ? [0, 1] : [0]);

        Assert.Equal("Succeeded", Field(recheck, "state"));
        var saved = recheck.GetProperty("findings").EnumerateArray()
            .ToDictionary(f => f.GetProperty("findingIndex").GetInt32(), f => (Field(f, "gate"), Field(f, "verdict"), Field(f, "state")));
        Assert.Equal(("Passed", "Addressed", "Open"), saved[0]);
        Assert.Equal(second == Defect ? ("Passed", "Addressed", "Open") : ("OwnerRejected", "RejectedByOwner", "Open"), saved[1]);
        RequireContinues(await HistoryAsync(client, project, proposal.Id));
    }

    [Fact]
    public async Task Recheck_is_saved_when_every_classification_occurs_at_once()
    {
        string[] classes = ["NonBlockingImprovement", "NeedsVerification", Defect, "PlanChangeRequired", "SpecificationAmbiguity"];
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var lead = await LeadWithFindingAsync(project, run, client, Findings(classes.Length));
        var proposal = await ClassifyAllAsync(client, project,
            await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, lead.Id)),
            f => classes[f.Reference.FindingIndex]);

        var (_, recheck) = await RepairAndRecheckAsync(client, project, proposal, 2);

        Assert.Equal("Succeeded", Field(recheck, "state"));
        Assert.Equal(classes.Select(c => c == Defect ? "Addressed" : "RejectedByOwner"), recheck.GetProperty("findings")
            .EnumerateArray().OrderBy(f => f.GetProperty("findingIndex").GetInt32()).Select(f => Field(f, "verdict")));
        RequireContinues(await HistoryAsync(client, project, proposal.Id));
    }

    [Fact]
    public async Task Staged_repair_with_a_rejected_finding_is_rechecked_and_saved()
    {
        var (project, run, _) = await SeedAsync(
            html: "<!doctype html><html><body><h1>Notes</h1><script src=\"app.js\"></script></body></html>",
            extraFiles: [new EngineeringFileChange("app.js", "Script logic", "let old = 1;")]);
        using var client = host.CreateAuthenticatedClient();
        host.Chat.LeadFileReplies["app.js"] = """
            {"disposition":"ChangesRequested","summary":"The script has an incomplete notes implementation.",
             "findings":[{"severity":"Major","category":"Correctness","path":"app.js","line":1,
             "evidence":"let old = 1;","impact":"Notes are not stored.","resolution":"Implement notes storage.",
             "verification":"Check the saved notes list."}]}
            """;
        LeadReviewView lead;
        try
        {
            lead = await LeadWithFindingAsync(project, run, client, Findings(2));
        }
        finally
        {
            host.Chat.LeadFileReplies.Remove("app.js");
        }

        var proposal = await ClassifyAllAsync(client, project,
            await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, lead.Id)),
            f => f.Reference.FindingIndex == 0 ? Defect : "NonBlockingImprovement");
        var recheckReply = host.Chat.LeadRecheckReply;
        try
        {
            host.Chat.EngineerScript.Enqueue(("""
                {"summary":"Repairs the entry point.","files":[{"path":"index.html","purpose":"Browser entry point",
                 "content":"<!doctype html><html><body><h2>Saved notes</h2><script src=\"app.js\" defer></script></body></html>"}],"verificationNotes":[]}
                """, null));
            host.Chat.EngineerScript.Enqueue(("""
                {"summary":"Repairs the script.","files":[{"path":"app.js","purpose":"Script logic",
                 "content":"const notes = []; function addNote(text) { notes.push(text); }"}],"verificationNotes":[]}
                """, null));
            var cycle = await AdmitRepairAsync(project, client, new RepairCycleRequest(proposal.Id, proposal.ProposalSha256,
                ["app.js", "index.html"], true, StagedProtocol: StagedRepairProtocol.Version,
                TriageSha256: proposal.TriageSha256, TriageRevision: proposal.Revision));
            Assert.Equal(JobState.Succeeded, await WaitAsync(Field(cycle, "id")));
            host.Chat.LeadRecheckReply = Verdicts(proposal.Snapshot.ReviewId, 0);

            var recheck = await RecheckToCompletionAsync(project, Field(cycle, "id"), client);

            Assert.Equal("Succeeded", Field(recheck, "state"));
            Assert.Equal(["Addressed", "Addressed", "RejectedByOwner"], recheck.GetProperty("findings").EnumerateArray()
                .Select(f => Field(f, "verdict")).Order(StringComparer.Ordinal));
            RequireContinues(await HistoryAsync(client, project, proposal.Id));
        }
        finally
        {
            host.Chat.LeadRecheckReply = recheckReply;
        }
    }

    [Theory]
    [InlineData("NonBlockingImprovement", "Progress", "Continue")]
    [InlineData(Defect, "NoProgress", "ChangeStrategy")]
    public async Task New_review_finding_counts_against_the_round_until_the_owner_rejects_it(string answer, string outcome,
        string action)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var first = await ClassifiedProposalAsync(project, run, client);
        var (child, _) = await RepairAndRecheckAsync(client, project, first, 0);
        RequireContinues(await HistoryAsync(client, project, first.Id));

        // The review of the repaired source raises something new. Until the owner answers, it counts.
        var review = await LeadWithFindingAsync(project, child, client,
            RepairLeadFinding.Replace("<h1>Notes</h1>", "<h2>Saved notes</h2>", StringComparison.Ordinal));
        var before = await HistoryAsync(client, project, first.Id);
        Assert.Equal("ChangeStrategy", before.GetProperty("decision").GetProperty("action").GetString());

        await ClassifyAllAsync(client, project,
            await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, review.Id)), _ => answer);

        var after = await HistoryAsync(client, project, first.Id);
        Assert.Equal([outcome], after.GetProperty("outcomes").EnumerateArray().Select(o => o.GetString()!));
        Assert.Equal(action, after.GetProperty("decision").GetProperty("action").GetString());
    }
}
