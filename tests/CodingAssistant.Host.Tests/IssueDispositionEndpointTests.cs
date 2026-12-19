using System.Net;
using System.Net.Http.Json;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string StaticLeadFinding = """
        {"disposition":"ApprovedWithRecommendations","summary":"Static layering note about the notes entry page.",
         "findings":[{"severity":"Minor","category":"Architecture","path":"index.html","line":1,
          "evidence":"<h1>Notes</h1>","impact":"The entry markup mixes presentation and listing concerns.",
          "resolution":"Separate the listing from the entry markup.","verification":"Review the page structure."}]}
        """;

    private static string DispositionUrl(ProjectId project, string issueId) =>
        $"/api/projects/{project}/engineering-issues/{issueId}/disposition";

    private async Task<LeadReviewView> LeadWithReplyAsync(ProjectId project, string run, HttpClient client, string reply)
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

    private async Task<EngineeringIssuePage> IssuesPageAsync(ProjectId project, string run, HttpClient client) =>
        (await client.GetFromJsonAsync<EngineeringIssuePage>(IssueUrl(project, run), Token))!;

    private static EngineeringIssue LeadIssue(EngineeringIssuePage page) =>
        page.Issues.Single(i => i.Issue.Finding.Origin == "LeadSoftwareEngineer").Issue;

    private static object DispositionBody(bool ownerAuthorized = true, int expectedRevision = 0,
        string rationale = "Reviewed: the layering is acceptable for this slice.") =>
        new { rationale, expectedRevision, ownerAuthorized };

    [Fact]
    public async Task Owner_disposition_of_a_static_architecture_issue_reads_back_dispositioned_with_owner_and_rationale()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithReplyAsync(project, run, client, StaticLeadFinding);
        var issue = LeadIssue(await IssuesPageAsync(project, run, client));

        using var response = await client.PostAsJsonAsync(DispositionUrl(project, issue.Id), DispositionBody(), Token);

        response.EnsureSuccessStatusCode();
        var record = (await response.Content.ReadFromJsonAsync<IssueDispositionRecord>(cancellationToken: Token))!;
        Assert.Equal(("Dispose", 1, "owner"), (record.Decision, record.Revision, record.OwnerId));
        var after = LeadIssue(await IssuesPageAsync(project, run, client));
        Assert.Equal("Dispositioned", after.State);
        var entry = Assert.Single(after.Dispositions!);
        Assert.Equal("Reviewed: the layering is acceptable for this slice.", entry.Rationale);
    }

    [Fact]
    public async Task Disposition_without_owner_authorization_is_refused_and_the_issue_stays_open()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithReplyAsync(project, run, client, StaticLeadFinding);
        var issue = LeadIssue(await IssuesPageAsync(project, run, client));

        using var response = await client.PostAsJsonAsync(DispositionUrl(project, issue.Id),
            DispositionBody(ownerAuthorized: false), Token);

        await PlanningEndpointTests.Refused(response, HttpStatusCode.BadRequest, "INVALID_INPUT");
        var after = LeadIssue(await IssuesPageAsync(project, run, client));
        Assert.Equal("Open", after.State);
        Assert.Empty(after.Dispositions ?? []);
    }

    [Fact]
    public async Task Disposition_of_a_correctness_issue_is_refused_and_the_issue_stays_open()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithFindingAsync(project, run, client);
        var issue = LeadIssue(await IssuesPageAsync(project, run, client));

        using var response = await client.PostAsJsonAsync(DispositionUrl(project, issue.Id), DispositionBody(), Token);

        await PlanningEndpointTests.Refused(response, HttpStatusCode.BadRequest, "INVALID_INPUT");
        var after = LeadIssue(await IssuesPageAsync(project, run, client));
        Assert.Equal("Open", after.State);
        Assert.Empty(after.Dispositions ?? []);
    }

    [Fact]
    public async Task Disposition_of_an_issue_that_does_not_exist_is_not_found()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithReplyAsync(project, run, client, StaticLeadFinding);

        using var response = await client.PostAsJsonAsync(DispositionUrl(project, Sha256Hex.Of("missing").Value),
            DispositionBody(), Token);

        await PlanningEndpointTests.Refused(response, HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Second_disposition_at_a_stale_revision_is_a_conflict_and_leaves_one_revision()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        await LeadWithReplyAsync(project, run, client, StaticLeadFinding);
        var issue = LeadIssue(await IssuesPageAsync(project, run, client));
        using (var first = await client.PostAsJsonAsync(DispositionUrl(project, issue.Id), DispositionBody(), Token))
        {
            first.EnsureSuccessStatusCode();
        }

        using var stale = await client.PostAsJsonAsync(DispositionUrl(project, issue.Id),
            DispositionBody(expectedRevision: 0), Token);

        await PlanningEndpointTests.Refused(stale, HttpStatusCode.Conflict, "STALE_REVISION");
        var after = LeadIssue(await IssuesPageAsync(project, run, client));
        Assert.Equal(1, Assert.Single(after.Dispositions!).Revision);
    }
}
