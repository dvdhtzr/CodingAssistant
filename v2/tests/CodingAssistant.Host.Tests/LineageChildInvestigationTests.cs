using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string ResidualLineageRecheck = """
        {"verdict":"NotAddressed","rationale":"Independent static evidence still indicates a listing concern."}
        """;

    private static async Task<LineageRepairView> AwaitChildInvestigationAsync(ILineageRepairStore store, ProjectId project,
        string authorityId, string expected)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        LineageRepairView? last = null;
        try
        {
            while (true)
            {
                last = await store.GetAsync(project, authorityId, timeout.Token);
                if (last.ChildInvestigation?.State == expected)
                {
                    return last;
                }

                if (last.Refusal is not null || last.ChildInvestigation?.State is "ReviewUnsuccessful" or "InvestigationStopped")
                {
                    Assert.Fail($"Unexpected child investigation: {last.ChildInvestigation?.State}; refusal: {last.Refusal}");
                }

                await Task.Delay(50, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new InvalidOperationException($"Expected {expected}; last state {last?.ChildInvestigation?.State}; refusal {last?.Refusal}; reviews {string.Join(", ", last?.ChildReviews?.Select(r => r.Role + ":" + r.JobState + ":" + r.ErrorCode) ?? [])}.");
        }
    }

    [Theory]
    [InlineData("ImplementationDefect", "ScopedRepairCandidate", 2)]
    [InlineData("NeedsVerification", "NeedsOwnerDecision", 2)]
    [InlineData("Verified", "InvestigationStopped", 1)]
    public async Task Fresh_child_reviews_and_investigation_are_automatic_exact_and_do_not_authorize_a_second_write(
        string classification, string expected, int triageCalls)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, authority, request) = await PrepareLineageRepairAsync(project, run, client, 8);
        var originalEngineer = host.Chat.EngineerReply;
        var originalRecheck = host.Chat.LineageRecheckReply;
        var originalLead = host.Chat.LeadReply;
        var originalQa = host.Chat.QaReply;
        var originalTriage = host.Chat.TriageReply;
        try
        {
            host.Chat.EngineerReply = LineageRepairReply;
            host.Chat.LineageRecheckReply = ResidualLineageRecheck;
            host.Chat.LeadReply = RepairLeadFinding.Replace("<h1>Notes</h1>", "<h1>Saved notes</h1>", StringComparison.Ordinal);
            host.Chat.QaReply = RepairQaFinding.Replace("<h1>Notes</h1>", "<h1>Saved notes</h1>", StringComparison.Ordinal);
            host.Chat.TriageReply = originalTriage.Replace("ImplementationDefect", classification, StringComparison.Ordinal);
            var calls = host.Chat.TriageCalls;
            var engineers = host.Chat.EngineerCalls;
            var cycle = await AdmitLineageAsync(client, LineageUrl(project, session), request);
            var store = host.Services.GetRequiredService<ILineageRepairStore>();
            var result = await AwaitChildInvestigationAsync(store, project, request.GrantId!, expected);
            var handoff = Assert.IsType<LineageCoordinationHandoff>(result.CoordinationHandoff);
            var investigation = Assert.IsType<LineageChildInvestigationView>(result.ChildInvestigation);
            Assert.Equal(authority.ApprovalSha256, result.ApprovalSha256);
            Assert.Equal(cycle.RunId, handoff.Child.RunId);
            Assert.Equal(2, investigation.FindingCount);
            Assert.Equal(expected == "InvestigationStopped" ? 0 : 2, investigation.ClassifiedCount);
            Assert.Equal(calls + triageCalls, host.Chat.TriageCalls);
            Assert.Equal(engineers + 1, host.Chat.EngineerCalls);
            Assert.Single(result.Admissions);
            Assert.False(result.AutomaticContinuationEnabled);
            Assert.False(investigation.SourceWriteAuthorized);
            Assert.False(investigation.ApprovedPlanChanged);
            Assert.False(investigation.Verified);
            Assert.False(investigation.ExecutionEnabled);
            Assert.Equal(expected == "ScopedRepairCandidate" ? new[] { "index.html" } : Array.Empty<string>(),
                investigation.RepairCandidatePaths);

            var lead = Assert.Single(result.ChildReviews!, r => r.Role == "LeadSoftwareEngineer");
            var qa = Assert.Single(result.ChildReviews!, r => r.Role == "QaEngineer");
            Assert.All(result.ChildReviews!, r =>
            {
                Assert.Equal("Succeeded", r.JobState);
                Assert.Equal("Reviewed", r.ReviewState);
                Assert.True(Sha256Hex.IsValid(r.ReportsSha256));
            });
            var reviewStore = host.Services.GetRequiredService<ILeadReviewStore>();
            var leadView = await reviewStore.GetAsync(project, JobId.Parse(lead.ReviewId), Token);
            var qaView = await reviewStore.GetQaAsync(project, JobId.Parse(qa.ReviewId), Token);
            Assert.Equal(handoff.Child.SourceSha256, leadView.SourceSha256);
            Assert.Equal(handoff.Child.SourceSha256, qaView.SourceSha256);
            Assert.Equal(handoff.Child.LineageSha256, leadView.LineageSha256);
            Assert.Equal(handoff.Child.LineageSha256, qaView.LineageSha256);
            Assert.NotEqual(leadView.BindingSha256, qaView.BindingSha256);
            Assert.NotEqual(Assert.Single(leadView.Reports).LeaseId, Assert.Single(qaView.Reports).LeaseId);

            var jobs = host.Services.GetRequiredService<IJobStore>();
            var leadJob = await jobs.FindAsync(JobId.Parse(lead.ReviewId), Token);
            var qaJob = await jobs.FindAsync(JobId.Parse(qa.ReviewId), Token);
            var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
            var leadBinding = System.Text.Json.JsonSerializer.Deserialize<LeadReviewBinding>(leadJob!.PayloadJson, json)!;
            var qaBinding = System.Text.Json.JsonSerializer.Deserialize<LeadReviewBinding>(qaJob!.PayloadJson, json)!;
            Assert.Null(leadBinding.DelegatedOrigin);
            Assert.Null(qaBinding.DelegatedOrigin);
            Assert.Equal(handoff.Digest(), leadBinding.LineageOrigin!.HandoffSha256);
            Assert.Equal(handoff.RecheckJobId, leadBinding.LineageOrigin.PredecessorJobId);
            Assert.Equal(lead.ReviewId, qaBinding.LineageOrigin!.PredecessorJobId);
            var dispatch = host.Services.GetRequiredService<ILineageChildReviewStore>();
            var replay = await dispatch.AdmitNextAsync(project, JobId.Parse(handoff.RecheckJobId), AgentRole.LeadSoftwareEngineer,
                leadView.Model, leadView.ModelDigest, DateTimeOffset.UtcNow, Token);
            Assert.NotNull(replay);
            Assert.False(replay.Created);
            Assert.Equal(lead.ReviewId, replay.Id.Value);

            var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await factory.CreateDbContextAsync(Token);
            Assert.Equal(2, await db.EngineeringRuns.CountAsync(r => r.ProjectId == project, Token));
            var proposals = await db.RepairProposals.Where(p => p.ProjectId == project && p.RunId == cycle.RunId).ToListAsync(Token);
            Assert.Equal(2, proposals.Count);
            if (expected != "InvestigationStopped")
            {
                foreach (var proposal in proposals)
                {
                    var receipt = Assert.IsType<DelegatedTriageReceipt>(Assert.Single(proposal.Decisions()).Delegated);
                    Assert.Equal(handoff.ChildSessionId, receipt.Binding.SessionId);
                    Assert.Equal(handoff.Child.SourceSha256, receipt.Binding.Source.SourceSha256);
                    var lease = await db.InferenceLeases.SingleAsync(l => l.Id == receipt.LeaseId, Token);
                    Assert.Equal(AgentRole.TechnicalLead, lease.Role);
                    Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
                    Assert.Equal(handoff.Child.SourceSha256, lease.SourceSha256);
                    var plan = Assert.Single(investigation.Plans, p => p.Plan.ProposalId == proposal.Id);
                    Assert.Equal(plan.Plan.Digest(), plan.BindingSha256);
                    Assert.Contains(plan.Plan.Actions, a => a.ClassificationJobId == receipt.JobId &&
                        a.RootCauseHypothesis == receipt.RootCauseHypothesis);
                }
            }

            Assert.Equal(handoff.Child.SourceSha256, (await ReadSourceAsync(project, cycle.RunId)).State.SourceFingerprint());
            if (expected == "ScopedRepairCandidate")
            {
                var qaLease = Assert.Single(qaView.Reports).LeaseId;
                var accepted = await db.InferenceLeases.SingleAsync(l => l.Id == qaLease, Token);
                db.InferenceLeases.Remove(accepted);
                await db.SaveChangesAsync(Token);
                var damaged = await store.GetAsync(project, request.GrantId!, Token);
                Assert.False(damaged.Current);
                Assert.Null(damaged.ChildInvestigation);
                Assert.NotNull(damaged.Refusal);
            }
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LineageRecheckReply = originalRecheck;
            host.Chat.LeadReply = originalLead;
            host.Chat.QaReply = originalQa;
            host.Chat.TriageReply = originalTriage;
        }
    }

    [Fact]
    public async Task Fresh_child_lead_failure_does_not_dispatch_qa_or_investigation()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, _, request) = await PrepareLineageRepairAsync(project, run, client, 8);
        var originalEngineer = host.Chat.EngineerReply;
        var originalRecheck = host.Chat.LineageRecheckReply;
        var originalLead = host.Chat.LeadReply;
        try
        {
            host.Chat.EngineerReply = LineageRepairReply;
            host.Chat.LineageRecheckReply = ResidualLineageRecheck;
            host.Chat.LeadReply = """{"disposition":"Verified","summary":"Invalid reviewer response.","findings":[]}""";
            var calls = host.Chat.TriageCalls;
            var cycle = await AdmitLineageAsync(client, LineageUrl(project, session), request);
            var store = host.Services.GetRequiredService<ILineageRepairStore>();
            var stopped = await AwaitChildInvestigationAsync(store, project, request.GrantId!, "ReviewUnsuccessful");
            var review = Assert.Single(stopped.ChildReviews!);
            Assert.Equal("LeadSoftwareEngineer", review.Role);
            Assert.Equal("Failed", review.JobState);
            Assert.Equal(calls, host.Chat.TriageCalls);
            Assert.Single(stopped.Admissions);
            Assert.Empty(stopped.ChildInvestigation!.RepairCandidatePaths);
            var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await factory.CreateDbContextAsync(Token);
            Assert.Empty(await db.RepairProposals.Where(p => p.ProjectId == project && p.RunId == cycle.RunId).ToListAsync(Token));
            Assert.Equal(2, await db.EngineeringRuns.CountAsync(r => r.ProjectId == project, Token));
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LineageRecheckReply = originalRecheck;
            host.Chat.LeadReply = originalLead;
        }
    }

    [Fact]
    public async Task Revocation_during_fresh_child_investigation_refuses_late_classification_and_further_dispatch()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, _, request) = await PrepareLineageRepairAsync(project, run, client, 8);
        var gate = new ScriptedChat.ReplyGate();
        var originalEngineer = host.Chat.EngineerReply;
        var originalRecheck = host.Chat.LineageRecheckReply;
        var originalLead = host.Chat.LeadReply;
        var originalQa = host.Chat.QaReply;
        try
        {
            host.Chat.EngineerReply = LineageRepairReply;
            host.Chat.LineageRecheckReply = ResidualLineageRecheck;
            host.Chat.LeadReply = RepairLeadFinding.Replace("<h1>Notes</h1>", "<h1>Saved notes</h1>", StringComparison.Ordinal);
            host.Chat.QaReply = RepairQaFinding.Replace("<h1>Notes</h1>", "<h1>Saved notes</h1>", StringComparison.Ordinal);
            host.Chat.TriageGate = gate;
            var cycle = await AdmitLineageAsync(client, LineageUrl(project, session), request);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);
            var store = host.Services.GetRequiredService<ILineageRepairStore>();
            var view = await store.GetAsync(project, request.GrantId!, Token);
            var handoff = Assert.IsType<LineageCoordinationHandoff>(view.CoordinationHandoff);
            var triage = host.Services.GetRequiredService<IDelegatedTriageStore>();
            var pending = Assert.Single(await triage.ListAsync(project, handoff.ChildSessionId, Token));
            await store.RevokeAsync(project, request.GrantId!,
                new ChangeCollaborationRequest(view.Revision, view.ApprovalSha256,
                    "REVOKE LINEAGE REPAIR " + view.ApprovalSha256), Token);
            gate.Release.TrySetResult();
            var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(pending.Id), Token)
                .WaitAsync(TimeSpan.FromSeconds(30), Token);
            Assert.Equal(JobState.Failed, finished.State);
            Assert.Null(Assert.Single(await triage.ListAsync(project, handoff.ChildSessionId, Token)).Decision);
            var stopped = await store.GetAsync(project, request.GrantId!, Token);
            Assert.False(stopped.Current);
            Assert.Single(stopped.Admissions);
            Assert.Null(stopped.ChildInvestigation);
            var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await factory.CreateDbContextAsync(Token);
            Assert.Equal(2, await db.EngineeringRuns.CountAsync(r => r.ProjectId == project, Token));
            Assert.All(await db.RepairProposals.Where(p => p.ProjectId == project && p.RunId == cycle.RunId).ToListAsync(Token),
                p => Assert.Empty(p.Decisions()));
        }
        finally
        {
            gate.Release.TrySetResult();
            host.Chat.TriageGate = null;
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LineageRecheckReply = originalRecheck;
            host.Chat.LeadReply = originalLead;
            host.Chat.QaReply = originalQa;
        }
    }
}
