using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string RepairLeadFinding = """
        {"disposition":"ChangesRequested","summary":"Static concern about the notes entry page.",
         "findings":[{"severity":"Major","category":"Correctness","path":"index.html","line":1,
          "evidence":"<h1>Notes</h1>","impact":"The page may not list saved notes.",
          "resolution":"Inspect the listing logic.","verification":"Check rendering of a saved note."}]}
        """;

    private const string RepairLeadArchitectureFinding = """
        {"disposition":"ChangesRequested","summary":"Static architecture concern about the notes entry page.",
         "findings":[{"severity":"Major","category":"Architecture","path":"index.html","line":1,
          "evidence":"<h1>Notes</h1>","impact":"Listing logic is mixed into the page markup.",
          "resolution":"Move listing logic out of the page.","verification":"Check the page renders saved notes."}]}
        """;

    private const string RepairQaFinding = """
        {"summary":"Static QA concern about the notes entry page.",
         "findings":[{"severity":"Major","requirement":"The page lists saved notes",
          "evidence":"The title is present but listing logic is uncertain.",
          "recommendation":"Inspect rendering of saved notes.","criterionId":"notes-page:1","sourceExcerpt":"<h1>Notes</h1>"}],
         "manualChecks":["Add a note and inspect the page."],"implementationEvidence":[],"crossFileObservations":[]}
        """;

    private static string ProposalUrl(ProjectId project) => $"/api/projects/{project}/repair-proposals";

    private static string IssueUrl(ProjectId project, string? run = null) =>
        $"/api/projects/{project}/engineering-issues" + (run is null ? "" : "?runId=" + run);

    private async Task<LeadReviewView> LeadWithFindingAsync(ProjectId project, string run, HttpClient client,
        string leadReply = RepairLeadFinding)
    {
        var original = host.Chat.LeadReply;
        try
        {
            host.Chat.LeadReply = leadReply;
            return await RunLeadAsync(project, run, client);
        }
        finally
        {
            host.Chat.LeadReply = original;
        }
    }

    private async Task<QaReviewView> QaWithFindingAsync(ProjectId project, string run, HttpClient client)
    {
        var original = host.Chat.QaReply;
        try
        {
            host.Chat.QaReply = RepairQaFinding;
            return await RunQaAsync(project, run, client);
        }
        finally
        {
            host.Chat.QaReply = original;
        }
    }

    private async Task<RepairProposalView> ProposeRepairAsync(ProjectId project, HttpClient client,
        CreateRepairProposalRequest request)
    {
        using var response = await client.PostAsJsonAsync(ProposalUrl(project), request, Token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;
    }

    private static ClassifyRepairFindingRequest ClassifyRequest(RepairProposalView proposal, string classification = "ImplementationDefect") =>
        new(proposal.ProposalSha256, proposal.Revision, "index.html", 0, classification, "Inspect the exact cited source construct.");

    [Fact]
    public async Task Engineering_issues_group_exact_repeats_but_preserve_independent_roles_and_all_receipts()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(IssueUrl(project), Token)).StatusCode);
        var empty = (await client.GetFromJsonAsync<EngineeringIssuePage>(IssueUrl(project), Token))!;
        Assert.Empty(empty.Issues);
        var first = await LeadWithFindingAsync(project, run, client);
        var second = await LeadWithFindingAsync(project, run, client);
        var qa = await QaWithFindingAsync(project, run, client);

        var issues = (await client.GetFromJsonAsync<EngineeringIssuePage>(IssueUrl(project, run), Token))!;
        Assert.True(issues.CurrentSource);
        Assert.False(issues.Verified);
        Assert.Equal(2, issues.Issues.Count);
        var lead = issues.Issues.Single(i => i.Issue.Finding.Origin == "LeadSoftwareEngineer").Issue;
        Assert.Equal(2, lead.References.Count);
        Assert.Contains(lead.References, r => r.ReviewId == first.Id && !r.LatestReview);
        Assert.Contains(lead.References, r => r.ReviewId == second.Id && r.LatestReview);
        var qaIssue = issues.Issues.Single(i => i.Issue.Finding.Origin == "QaEngineer").Issue;
        Assert.Equal(qa.Id, Assert.Single(qaIssue.References).ReviewId);
        Assert.All(issues.Issues, i =>
        {
            Assert.True(Sha256Hex.IsValid(i.Issue.Id));
            Assert.Equal("Open", i.Issue.State);
            Assert.False(i.Issue.Verified);
        });
    }

    [Fact]
    public async Task Owner_repair_triage_is_exact_durable_and_idempotent_without_source_write_authority()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var lead = await LeadWithFindingAsync(project, run, client);
        var request = new CreateRepairProposalRequest(null, lead.Id);
        var proposal = await ProposeRepairAsync(project, client, request);
        var again = await ProposeRepairAsync(project, client, request);
        Assert.Equal(proposal.Id, again.Id);
        Assert.Equal(proposal.ProposalSha256, again.ProposalSha256);
        Assert.True(proposal.Current);
        Assert.Equal("NeedsTriage", proposal.State);
        Assert.Empty(proposal.CandidatePaths);
        Assert.Equal(lead.SourceSha256, proposal.Snapshot.SourceSha256);
        Assert.Equal(lead.ModelDigest, proposal.Snapshot.ModelDigest);
        Assert.Equal(lead.BindingSha256, proposal.Snapshot.ReviewBindingSha256);
        Assert.Equal(lead.Reports.Single().LeaseId, Assert.Single(proposal.Snapshot.Findings).Reference.LeaseId);

        var url = ProposalUrl(project) + "/" + proposal.Id + "/triage";
        var classification = ClassifyRequest(proposal);
        var classifiedResponse = await client.PostAsJsonAsync(url, classification, Token);
        classifiedResponse.EnsureSuccessStatusCode();
        var classified = (await classifiedResponse.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;
        Assert.Equal("Classified", classified.State);
        Assert.Equal(1, classified.Revision);
        Assert.Equal(["index.html"], classified.CandidatePaths);
        Assert.False(classified.SourceWriteAuthorized);
        Assert.False(classified.ExecutionEnabled);
        Assert.NotEqual(proposal.TriageSha256, classified.TriageSha256);

        var retry = await client.PostAsJsonAsync(url, classification, Token);
        retry.EnsureSuccessStatusCode();
        Assert.Equal(classified.TriageSha256, (await retry.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!.TriageSha256);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url,
            classification with { Classification = "NeedsVerification" }, Token)).StatusCode);

        var persisted = (await client.GetFromJsonAsync<RepairProposalView>(url, Token))!;
        Assert.Equal(classified.TriageSha256, persisted.TriageSha256);
        var latest = await client.GetFromJsonAsync<JsonElement>(ProposalUrl(project) + "/latest", Token);
        Assert.Equal(proposal.Id, Field(latest.GetProperty("snapshot"), "id"));
        var issue = Assert.Single((await client.GetFromJsonAsync<EngineeringIssuePage>(IssueUrl(project), Token))!.Issues);
        Assert.Equal("Open", issue.Issue.State);
        Assert.Equal("ImplementationDefect", Assert.Single(issue.Triage).Decision.Classification);
        Assert.Equal(lead.SourceSha256, (await ReadSourceAsync(project, run)).State.SourceFingerprint());
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Equal(1, await context.RepairProposals.CountAsync(p => p.ProjectId == project, Token));
        Assert.Equal(1, await context.EngineeringRuns.CountAsync(r => r.ProjectId == project, Token));
    }

    [Fact]
    public async Task Qa_repair_proposal_preserves_criterion_and_nonimplementation_triage_does_not_select_a_path()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var qa = await QaWithFindingAsync(project, run, client);
        var proposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(qa.Id));
        Assert.Equal("QaEngineer", proposal.Snapshot.Origin);
        Assert.Equal("notes-page:1", Assert.Single(proposal.Snapshot.Findings).Finding.CriterionId);
        var response = await client.PostAsJsonAsync(ProposalUrl(project) + "/" + proposal.Id + "/triage",
            ClassifyRequest(proposal, "NeedsVerification"), Token);
        response.EnsureSuccessStatusCode();
        var result = (await response.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;
        Assert.Equal("Classified", result.State);
        Assert.Empty(result.CandidatePaths);
        Assert.False(result.SourceWriteAuthorized);
    }

    [Fact]
    public async Task Proposal_and_triage_reject_wrong_role_project_hash_path_index_and_revision()
    {
        var (project, run, _) = await SeedAsync();
        var other = await host.SeedProjectAsync();
        using var client = host.CreateAuthenticatedClient();
        using var anonymous = host.CreateClient();
        var review = await LeadWithFindingAsync(project, run, client);
        var request = new CreateRepairProposalRequest(null, review.Id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(ProposalUrl(project), request, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(ProposalUrl(other.Id), request, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(ProposalUrl(project), new CreateRepairProposalRequest(review.Id), Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(ProposalUrl(project),
            new CreateRepairProposalRequest(review.Id, review.Id), Token)).StatusCode);
        var proposal = await ProposeRepairAsync(project, client, request);
        var url = ProposalUrl(project) + "/" + proposal.Id + "/triage";
        var classification = ClassifyRequest(proposal);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ProposalUrl(other.Id) + "/" + proposal.Id + "/triage", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url,
            classification with { ProposalSha256 = Sha256Hex.Of("wrong").Value }, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(url,
            classification with { Path = "INDEX.HTML" }, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(url,
            classification with { Index = 9 }, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url,
            classification with { ExpectedRevision = 7 }, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(url,
            classification with { Classification = "Verified" }, Token)).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<RepairProposalView>(url, Token))!.Decisions);
    }

    [Fact]
    public async Task New_clean_review_does_not_erase_prior_blocker_or_authorize_old_proposal()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var prior = await LeadWithFindingAsync(project, run, client);
        var proposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, prior.Id));
        var clean = await RunLeadAsync(project, run, client);
        Assert.Equal("Approved", clean.Disposition);
        var issues = (await client.GetFromJsonAsync<EngineeringIssuePage>(IssueUrl(project), Token))!;
        var blocker = Assert.Single(issues.Issues).Issue;
        Assert.False(blocker.LatestReview);
        Assert.Equal("Open", blocker.State);
        Assert.Equal("Major", blocker.Finding.Severity);
        Assert.Equal(prior.Id, Assert.Single(blocker.References).ReviewId);
        var url = ProposalUrl(project) + "/" + proposal.Id + "/triage";
        Assert.False((await client.GetFromJsonAsync<RepairProposalView>(url, Token))!.Current);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, ClassifyRequest(proposal), Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(ProposalUrl(project),
            new CreateRepairProposalRequest(null, clean.Id), Token)).StatusCode);
    }

    [Fact]
    public async Task Lost_review_receipt_prevents_triage_but_preserves_historical_finding()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var review = await QaWithFindingAsync(project, run, client);
        var proposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(review.Id));
        var leaseId = review.Reports.Single().LeaseId;
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.InferenceLeases.Where(l => l.Id == leaseId).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ModelDigest, (string?)null), Token);
        }

        var issue = Assert.Single((await client.GetFromJsonAsync<EngineeringIssuePage>(IssueUrl(project), Token))!.Issues);
        Assert.False(Assert.Single(issue.Issue.References).Current);
        Assert.Equal("Open", issue.Issue.State);
        var url = ProposalUrl(project) + "/" + proposal.Id + "/triage";
        Assert.False((await client.GetFromJsonAsync<RepairProposalView>(url, Token))!.Current);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, ClassifyRequest(proposal), Token)).StatusCode);
    }

    [Fact]
    public async Task Triage_requires_every_exact_finding_and_refuses_ungrounded_repair_paths()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var original = host.Chat.QaReply;
        QaReviewView qa;
        try
        {
            host.Chat.QaReply = """
                {"summary":"Static QA contains two distinct concerns.","findings":[
                 {"severity":"Major","requirement":"The page lists saved notes",
                  "evidence":"Only the heading is visible in source.","recommendation":"Inspect listing implementation.",
                  "criterionId":"notes-page:1","sourceExcerpt":"<h1>Notes</h1>"},
                 {"severity":"Minor","requirement":"Accessibility usability","evidence":"Keyboard usability needs inspection.",
                  "recommendation":"Check the tab navigation manually."}],
                 "manualChecks":["Check the list and keyboard navigation."]}
                """;
            qa = await RunQaAsync(project, run, client);
        }
        finally
        {
            host.Chat.QaReply = original;
        }

        var proposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(qa.Id));
        var url = ProposalUrl(project) + "/" + proposal.Id + "/triage";
        var first = await client.PostAsJsonAsync(url, ClassifyRequest(proposal), Token);
        first.EnsureSuccessStatusCode();
        var pending = (await first.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;
        Assert.Equal("NeedsTriage", pending.State);
        Assert.Empty(pending.CandidatePaths);
        var second = ClassifyRequest(pending) with { Index = 1 };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(url, second, Token)).StatusCode);
        var accepted = await client.PostAsJsonAsync(url, second with { Classification = "NeedsVerification" }, Token);
        accepted.EnsureSuccessStatusCode();
        var completed = (await accepted.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;
        Assert.Equal(2, completed.Revision);
        Assert.Equal(["index.html"], completed.CandidatePaths);
        Assert.False(completed.SourceWriteAuthorized);
    }

    [Fact]
    public async Task New_source_run_preserves_old_issue_history_but_invalidates_repair_proposal()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var qa = await QaWithFindingAsync(project, run, client);
        var proposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(qa.Id));
        var store = host.Services.GetRequiredService<IEngineeringStore>();
        var newer = await store.AdmitAsync(project, admission => Task.FromResult(
            EngineeringRunState.Admit(admission.Planning, "qwen2.5-coder:14b", DateTimeOffset.UtcNow)), Token);
        var latest = (await client.GetFromJsonAsync<EngineeringIssuePage>(IssueUrl(project), Token))!;
        Assert.Equal(newer.Run.Id, latest.RunId);
        Assert.Empty(latest.Issues);
        var old = (await client.GetFromJsonAsync<EngineeringIssuePage>(IssueUrl(project, run), Token))!;
        Assert.False(old.CurrentSource);
        Assert.Equal("Open", Assert.Single(old.Issues).Issue.State);
        var historical = (await client.GetFromJsonAsync<RepairProposalView>(ProposalUrl(project) + "/" + proposal.Id + "/triage", Token))!;
        Assert.False(historical.Current);
        Assert.Empty(historical.CandidatePaths);
        await store.UpdateAsync(project, newer.Run.Id, (state, _) =>
        {
            state.Interrupt(false, DateTimeOffset.UtcNow);
            return (true, (AtlasLedgerEntry?)null);
        }, Token);
    }
}
