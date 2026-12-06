using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static string CollaborationUrl(ProjectId project) => $"/api/projects/{project}/collaboration";

    private async Task<string> ApproveCollaborationPolicyAsync(HttpClient client, ProjectId project, string run, bool repair = false)
    {
        var source = await ReadSourceAsync(project, run);
        var url = $"/api/projects/{project}/engineering-delegation";
        var proposed = await client.PostAsJsonAsync(url + "/propose", new
        {
            expectedRevision = 0,
            planSha256 = source.State.Run.PlanSha256,
            operations = repair
                ? new[] { "SendMessage", "ScheduleWork", "ReviewCode", "ReviewAcceptance", "RequestRepair", "WriteSource" }
                : new[] { "SendMessage", "ScheduleWork", "ReviewCode", "ReviewAcceptance" },
        }, Token);
        proposed.EnsureSuccessStatusCode();
        var policy = await proposed.Content.ReadFromJsonAsync<JsonElement>(Token);
        var hash = Field(policy, "policySha256");
        var approved = await client.PostAsJsonAsync(url + "/approve",
            new { revision = 1, policySha256 = hash, confirmation = "APPROVE " + hash }, Token);
        approved.EnsureSuccessStatusCode();
        return hash;
    }

    private async Task<CollaborationPreview> PreviewCollaborationAsync(HttpClient client, ProjectId project, string run) =>
        (await client.GetFromJsonAsync<CollaborationPreview>(CollaborationUrl(project) + "/preview?runId=" + run, Token))!;

    private async Task<CollaborationView> StartCollaborationAsync(HttpClient client, ProjectId project, string run, bool repair = false)
    {
        await ApproveCollaborationPolicyAsync(client, project, run, repair);
        var preview = await PreviewCollaborationAsync(client, project, run);
        var request = new StartCollaborationRequest(HexId.New(), run, preview.BindingSha256, "START " + preview.BindingSha256);
        using var response = await client.PostAsJsonAsync(CollaborationUrl(project), request, Token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CollaborationView>(Token))!;
    }

    private static ChangeCollaborationRequest SessionChange(CollaborationView session, string action) =>
        new(session.Revision, session.BindingSha256, action + " " + session.BindingSha256);

    [Fact]
    public async Task Collaboration_preview_admission_is_exact_idempotent_and_does_not_dispatch()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var url = CollaborationUrl(project);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync(url + "/preview?runId=" + run, Token)).StatusCode);
        await ApproveCollaborationPolicyAsync(client, project, run);
        var preview = await PreviewCollaborationAsync(client, project, run);
        Assert.Equal(preview.Binding.Digest(), preview.BindingSha256);
        Assert.False(preview.RepairAuthorized);
        Assert.False(preview.ExecutionEnabled);
        var request = new StartCollaborationRequest(HexId.New(), run, preview.BindingSha256, "START " + preview.BindingSha256);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, request with { Confirmation = "START incorrect" }, Token)).StatusCode);
        var calls = host.Chat.EngineerCalls;
        var started = await client.PostAsJsonAsync(url, request, Token);
        started.EnsureSuccessStatusCode();
        var session = (await started.Content.ReadFromJsonAsync<CollaborationView>(Token))!;
        Assert.True(session.Current);
        Assert.Equal("AwaitingDecision", session.State);
        Assert.True(session.DispatchEnabled);
        Assert.True(session.IndependentReviewDispatchSupported);
        Assert.True(session.DecisionJobsSupported);
        Assert.False(session.RepairAuthorized);
        Assert.False(session.ExecutionEnabled);
        Assert.False(session.Verified);
        var replay = await client.PostAsJsonAsync(url, request, Token);
        replay.EnsureSuccessStatusCode();
        Assert.Equal(session, await replay.Content.ReadFromJsonAsync<CollaborationView>(Token));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, request with { RequestId = HexId.New() }, Token)).StatusCode);
        Assert.Equal(calls, host.Chat.EngineerCalls);
        var other = await host.SeedProjectAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(CollaborationUrl(other.Id) + "/" + session.Id, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(CollaborationUrl(other.Id) + "/" + session.Id + "/cancel",
            SessionChange(session, "CANCEL"), Token)).StatusCode);
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url + "/latest", Token)).StatusCode);
    }

    [Fact]
    public async Task Collaboration_restart_requires_exact_resume_and_revocation_still_allows_stop()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, run);
        var url = CollaborationUrl(project) + "/" + session.Id;
        await host.Services.GetRequiredService<ICollaborationStore>().RecoverAsync(Token);
        var interrupted = (await client.GetFromJsonAsync<CollaborationView>(url, Token))!;
        Assert.Equal("Interrupted", interrupted.State);
        Assert.False(interrupted.Current);
        Assert.Equal(session.Revision + 1, interrupted.Revision);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url + "/resume", SessionChange(session, "RESUME"), Token)).StatusCode);
        var resumedResponse = await client.PostAsJsonAsync(url + "/resume", SessionChange(interrupted, "RESUME"), Token);
        resumedResponse.EnsureSuccessStatusCode();
        var resumed = (await resumedResponse.Content.ReadFromJsonAsync<CollaborationView>(Token))!;
        Assert.Equal("AwaitingDecision", resumed.State);
        Assert.True(resumed.Current);
        Assert.Equal(interrupted.Revision + 1, resumed.Revision);
        var hash = resumed.Binding.PolicySha256;
        var revoked = await client.PostAsJsonAsync($"/api/projects/{project}/engineering-delegation/revoke",
            new { revision = resumed.Binding.PolicyRevision, policySha256 = hash, confirmation = "REVOKE " + hash }, Token);
        revoked.EnsureSuccessStatusCode();
        Assert.False((await client.GetFromJsonAsync<CollaborationView>(url, Token))!.Current);
        var cancelledResponse = await client.PostAsJsonAsync(url + "/cancel", SessionChange(resumed, "CANCEL"), Token);
        cancelledResponse.EnsureSuccessStatusCode();
        var cancelled = (await cancelledResponse.Content.ReadFromJsonAsync<CollaborationView>(Token))!;
        Assert.Equal("Cancelled", cancelled.State);
        Assert.False(cancelled.Current);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url + "/resume", SessionChange(cancelled, "RESUME"), Token)).StatusCode);
    }

    [Fact]
    public async Task Collaboration_refuses_tampered_delegation_operations_without_a_new_approval_digest()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, run);
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await factory.CreateDbContextAsync(Token))
        {
            await db.DelegationPolicies.Where(p => p.ProjectId == project).ExecuteUpdateAsync(setters =>
                setters.SetProperty(p => p.OperationsJson,
                    "[\"ReviewAcceptance\",\"ReviewCode\",\"ScheduleWork\",\"SendMessage\",\"WriteSource\"]"), Token);
        }

        var url = CollaborationUrl(project);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync(url + "/preview?runId=" + run, Token)).StatusCode);
        Assert.False((await client.GetFromJsonAsync<CollaborationView>(url + "/" + session.Id, Token))!.Current);
        var response = await client.PostAsJsonAsync(url + "/" + session.Id + "/cancel", SessionChange(session, "CANCEL"), Token);
        response.EnsureSuccessStatusCode();
        Assert.Equal("Cancelled", (await response.Content.ReadFromJsonAsync<CollaborationView>(Token))!.State);
    }

    private async Task<CommunicationSubmission> CreateCommunicationAsync(ProjectId project, string run, CollaborationView session,
        string raw, AgentRole from = AgentRole.SoftwareEngineer, string? messageId = null)
    {
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync(Token);
        var assignment = await db.EngineeringMessages.AsNoTracking().Where(m => m.ProjectId == project && m.RunId == run &&
            m.Kind == EngineeringMessageKind.TaskAssignment).OrderByDescending(m => m.Sequence).FirstAsync(Token);
        var scope = new CommunicationContext(project, run, assignment.WorkItemId, assignment.Sequence, from,
            session.Binding.PlanSha256, session.Binding.SourceSha256, session.Binding.PolicyRevision, session.Binding.PolicySha256,
            messageId ?? HexId.New());
        var reference = CommunicationSubmission.ReferenceFor(session.Id, session.Revision, scope);
        var lease = InferenceLease.Start(project, from, reference, scope.SourceSha256, PlanningScenario.Model, DateTimeOffset.UtcNow);
        var digest = Sha256Hex.Of("fixture model digest").Value;
        lease.Observe(new ResponseObservation(digest, digest, Sha256Hex.Of(raw).Value));
        lease.Finish(InferenceLeaseState.ResponseAccepted, DateTimeOffset.UtcNow);
        db.InferenceLeases.Add(lease);
        await db.SaveChangesAsync(Token);
        return new CommunicationSubmission(session.Id, session.Revision, scope, lease.Id, raw);
    }

    [Fact]
    public async Task Communication_requires_exact_accepted_reply_and_has_durable_filtered_readback_without_authority()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, run);
        const string raw = """
            {"toAgent":"TechnicalLead","kind":"Recommendation","summary":"Fixture conversation canary."}
            """;
        var submission = await CreateCommunicationAsync(project, run, session, raw);
        var store = host.Services.GetRequiredService<IAgentCommunicationStore>();
        var missing = await Assert.ThrowsAsync<DomainException>(() => store.PublishAsync(submission with { LeaseId = HexId.New() }, Token));
        Assert.Equal(ErrorCode.InferenceLeaseInterrupted, missing.Error);
        var changed = await Assert.ThrowsAsync<DomainException>(() => store.PublishAsync(submission with
        {
            RawReply = raw.Replace("canary", "forgery", StringComparison.Ordinal),
        }, Token));
        Assert.Equal(ErrorCode.InferenceLeaseInterrupted, changed.Error);
        var receipt = await store.PublishAsync(submission, Token);
        Assert.Equal(receipt, await store.PublishAsync(submission, Token));
        Assert.Equal(0, receipt.Depth);
        Assert.Equal(submission.LeaseId, receipt.LeaseId);

        var url = $"/api/projects/{project}/agent-communications";
        var inbox = await client.GetFromJsonAsync<JsonElement>(url + "?role=TechnicalLead&direction=inbox", Token);
        var row = Assert.Single(inbox.GetProperty("messages").EnumerateArray());
        Assert.Equal("SoftwareEngineer", Field(row, "fromAgent"));
        Assert.Equal("Fixture conversation canary.", Field(row, "summary"));
        Assert.False(row.GetProperty("authorityGranted").GetBoolean());
        Assert.Equal(receipt.Sequence, row.GetProperty("sequence").GetInt64());
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>(url + "?after=" + receipt.Sequence, Token)).GetProperty("messages").EnumerateArray());
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>(url + "?role=QaEngineer&direction=inbox", Token)).GetProperty("messages").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url + "?role=1", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PostAsJsonAsync(url, new { summary = "impersonation" }, Token)).StatusCode);
        var other = await host.SeedProjectAsync();
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>($"/api/projects/{other.Id}/agent-communications", Token))
            .GetProperty("messages").EnumerateArray());
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync(Token);
        var activity = Assert.Single(await db.ActivityEvents.Where(e => e.ProjectId == project &&
            e.ReferenceType == "AgentCommunication").ToListAsync(Token));
        Assert.DoesNotContain("canary", activity.PayloadJson, StringComparison.Ordinal);
        Assert.Equal("AgentProposal", activity.Origin.ToString());
        Assert.Equal(receipt.Sequence, activity.ReferenceSequence);
    }

    [Fact]
    public async Task Late_communication_is_rejected_after_interruption_and_resume_even_with_accepted_lease()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, run);
        const string raw = """
            {"toAgent":"TechnicalLead","kind":"Recommendation","summary":"Late fixture reply."}
            """;
        var submission = await CreateCommunicationAsync(project, run, session, raw);
        var store = host.Services.GetRequiredService<IAgentCommunicationStore>();
        await host.Services.GetRequiredService<ICollaborationStore>().RecoverAsync(Token);
        var url = CollaborationUrl(project) + "/" + session.Id;
        var interrupted = (await client.GetFromJsonAsync<CollaborationView>(url, Token))!;
        var response = await client.PostAsJsonAsync(url + "/resume", SessionChange(interrupted, "RESUME"), Token);
        response.EnsureSuccessStatusCode();
        var resumed = (await response.Content.ReadFromJsonAsync<CollaborationView>(Token))!;
        var stale = await Assert.ThrowsAsync<DomainException>(() => store.PublishAsync(submission, Token));
        Assert.Equal(ErrorCode.StaleRevision, stale.Error);
        var rebound = await Assert.ThrowsAsync<DomainException>(() => store.PublishAsync(submission with
        {
            SessionRevision = resumed.Revision,
        }, Token));
        Assert.Equal(ErrorCode.InferenceLeaseInterrupted, rebound.Error);
        Assert.Empty(await store.ListAsync(project, 0, null, "all", Token));
    }
}
