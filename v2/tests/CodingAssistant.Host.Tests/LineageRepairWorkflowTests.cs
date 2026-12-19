using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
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
    private const string LineageRepairReply = """
        {"summary":"Corrects the notes listing entry point.","files":[{"path":"index.html","purpose":"Browser entry point","content":"<!doctype html><html><body><h1>Saved notes</h1><p>Repaired listing</p></body></html>"}],"verificationNotes":["Inspect listing of saved notes."]}
        """;

    private static string LineageUrl(ProjectId project, CollaborationView session) =>
        CollaborationUrl(project) + "/" + session.Id + "/lineage-repair";

    private async Task<(CollaborationView Session, LineageRepairView Authority, DelegatedRepairRequest Request)>
        PrepareLineageRepairAsync(ProjectId project, string run, HttpClient client, int budget,
            string? leadReply = null, bool allowAdditionalConcerns = false, IReadOnlyList<string>? approvedPaths = null)
    {
        var session = await StartCollaborationAsync(client, project, run, repair: true);
        RepairProposalView proposal;
        if (leadReply is null)
        {
            proposal = await ClassifiedProposalAsync(project, run, client);
        }
        else
        {
            var lead = await LeadWithFindingAsync(project, run, client, leadReply);
            proposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, lead.Id));
            foreach (var finding in proposal.Snapshot.Findings)
            {
                using var classified = await client.PostAsJsonAsync(ProposalUrl(project) + "/" + proposal.Id + "/triage",
                    new ClassifyRepairFindingRequest(proposal.ProposalSha256, proposal.Revision, finding.Reference.Path,
                        finding.Reference.FindingIndex, "ImplementationDefect", "Inspect the exact cited source construct."), Token);
                classified.EnsureSuccessStatusCode();
                proposal = (await classified.Content.ReadFromJsonAsync<RepairProposalView>(Token))!;
            }
        }
        var request = new LineageRepairRequest(HexId.New(), proposal.Id, proposal.ProposalSha256,
            proposal.TriageSha256, proposal.Revision, approvedPaths ?? ["index.html"], budget, AllowInScopeAdditionalConcerns: allowAdditionalConcerns);
        var url = LineageUrl(project, session);
        using var previewResponse = await client.PostAsJsonAsync(url + "/preview", request, Token);
        previewResponse.EnsureSuccessStatusCode();
        var preview = (await previewResponse.Content.ReadFromJsonAsync<LineageRepairPreview>(Token))!;
        Assert.Equal(preview.Approval.Digest(), preview.ApprovalSha256);
        using var wrong = await client.PostAsJsonAsync(url, request with
        {
            ApprovalSha256 = preview.ApprovalSha256,
            Confirmation = "AUTHORIZE REPAIR " + preview.ApprovalSha256,
        }, Token);
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        var approval = request with
        {
            ApprovalSha256 = preview.ApprovalSha256,
            Confirmation = "AUTHORIZE LINEAGE REPAIR " + preview.ApprovalSha256,
        };
        using var approved = await client.PostAsJsonAsync(url, approval, Token);
        approved.EnsureSuccessStatusCode();
        var authority = (await approved.Content.ReadFromJsonAsync<LineageRepairView>(Token))!;
        Assert.True(authority.CanAdmitFirstRepair);
        Assert.Empty(authority.Admissions);
        var source = await ReadSourceAsync(project, run);
        var task = source.State.Sources.Single(f => f.Path == "index.html").LastWorkItemId;
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync(Token);
        var assignment = await db.EngineeringMessages.Where(m => m.ProjectId == project && m.RunId == run &&
            m.Kind == EngineeringMessageKind.TaskAssignment && m.WorkItemId == task).SingleAsync(Token);
        var original = host.Chat.DecisionReply;
        try
        {
            host.Chat.DecisionReply = """{"toAgent":"ProductOwner","kind":"RepairRequested","summary":"Repair the classified entry point defect.","requestedRole":"SoftwareEngineer"}""";
            var decision = await PostDecisionAsync(client, DecisionUrl(project, session),
                new StartCollaborationDecisionRequest(HexId.New(), session.Revision, session.BindingSha256, assignment.Sequence));
            Assert.Equal(JobState.Succeeded, (await WaitDecisionAsync(decision)).State);
            return (session, authority, new DelegatedRepairRequest(request.AuthorizationId, authority.ApprovalSha256,
                decision.Id, proposal.Id, proposal.ProposalSha256, proposal.TriageSha256, proposal.Revision, ["index.html"], true));
        }
        finally
        {
            host.Chat.DecisionReply = original;
        }
    }

    private static async Task<RepairCycleView> AdmitLineageAsync(HttpClient client, string url, DelegatedRepairRequest request)
    {
        using var response = await client.PostAsJsonAsync(url + "/admit", request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"Lineage admission failed ({(int)response.StatusCode}): {body}");
        return JsonSerializer.Deserialize<RepairCycleView>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private async Task<RepairRecheckJobView> AwaitLineageRecheckAsync(ProjectId project, string cycle)
    {
        var store = host.Services.GetRequiredService<IRepairRecheckStore>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while (true)
        {
            var recheck = await store.LatestAsync(project, JobId.Parse(cycle), timeout.Token);
            if (recheck is not null)
            {
                return recheck;
            }

            await Task.Delay(25, timeout.Token);
        }
    }

    private static async Task<LineageRepairView> AwaitCoordinationHandoffAsync(ILineageRepairStore store,
        ProjectId project, string authorityId)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while (true)
        {
            var view = await store.GetAsync(project, authorityId, timeout.Token);
            if (view.CoordinationHandoff is not null)
            {
                return view;
            }

            await Task.Delay(25, timeout.Token);
        }
    }

    [Theory]
    [InlineData("Addressed", 8, "StaticConcernsAddressed")]
    [InlineData("NotAddressed", 8, "Ready")]
    [InlineData("NotAddressed", 1, "Escalated")]
    public async Task Lineage_repair_consumes_once_and_automatically_rechecks_exact_child(string verdict, int budget, string state)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, _, request) = await PrepareLineageRepairAsync(project, run, client, budget);
        var url = LineageUrl(project, session);
        var originalEngineer = host.Chat.EngineerReply;
        var originalRecheck = host.Chat.LineageRecheckReply;
        try
        {
            host.Chat.EngineerReply = LineageRepairReply;
            host.Chat.LineageRecheckReply = JsonSerializer.Serialize(new
            {
                verdict,
                rationale = "The independent static recheck considered the saved repaired source.",
            });
            var calls = host.Chat.LineageRecheckCalls;
            var cycle = await AdmitLineageAsync(client, url, request);
            var jobs = host.Services.GetRequiredService<JobRunner>();
            Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(JobId.Parse(cycle.Id), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token)).State);
            var recheck = await AwaitLineageRecheckAsync(project, cycle.Id);
            Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(JobId.Parse(recheck.Id), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token)).State);
            var saved = await host.Services.GetRequiredService<IRepairRecheckStore>().GetAsync(project, JobId.Parse(recheck.Id), Token);
            var finding = Assert.Single(saved.Findings!);
            Assert.Equal(verdict, finding.Verdict);
            Assert.Equal("Open", finding.State);
            var receipt = Assert.IsType<LineageRecheckReceipt>(finding.Receipt);
            Assert.Equal(calls + 1, host.Chat.LineageRecheckCalls);
            var store = host.Services.GetRequiredService<ILineageRepairStore>();
            var read = state == "Ready"
                ? await AwaitCoordinationHandoffAsync(store, project, request.GrantId!)
                : await store.GetAsync(project, request.GrantId!, Token);
            var convergence = read.Convergence!;
            if (state == "Ready")
            {
                var handoff = Assert.IsType<LineageCoordinationHandoff>(read.CoordinationHandoff);
                Assert.True(read.Current);
                Assert.Equal(session.Id, handoff.PreviousSessionId);
                Assert.Equal(session.Revision, handoff.PreviousSessionRevision);
                Assert.Equal(convergence.Current, handoff.Child);
                Assert.Equal(cycle.Id, handoff.RepairJobId);
                Assert.Equal(recheck.Id, handoff.RecheckJobId);
                Assert.Equal(budget - 1, handoff.RemainingAdmissions);
                var sessions = host.Services.GetRequiredService<ICollaborationStore>();
                var retired = await sessions.GetAsync(project, session.Id, Token);
                Assert.Equal("Continued", retired.State);
                Assert.Equal(session.Revision + 1, retired.Revision);
                Assert.False(retired.Current);
                var child = await sessions.GetAsync(project, handoff.ChildSessionId, Token);
                Assert.True(child.Current);
                Assert.Equal(1, child.Revision);
                Assert.Equal(handoff.Child, child.Binding);
                Assert.False(child.RepairAuthorized);
                Assert.False(child.Verified);
                var recheckJob = await jobs.WaitAsync(JobId.Parse(recheck.Id), Token);
                Assert.False(await store.HandoffAfterRecheckAsync(project, JobId.Parse(recheck.Id), recheckJob.BindingSha256, Token));
                Assert.Equal(handoff, (await store.GetAsync(project, request.GrantId!, Token)).CoordinationHandoff);
                var investigated = await AwaitChildInvestigationAsync(store, project, request.GrantId!, "StaticReviewsNoFindings");
                Assert.Equal(2, investigated.ChildReviews!.Count);
                Assert.All(investigated.ChildReviews, review =>
                {
                    Assert.Equal("Succeeded", review.JobState);
                    Assert.Equal("Reviewed", review.ReviewState);
                });
            }
            else
            {
                Assert.Null(read.CoordinationHandoff);
            }
            Assert.Equal(state, convergence.State);
            Assert.Equal(budget - 1, convergence.RemainingAdmissions);
            Assert.Equal(cycle.Id, Assert.Single(read.Admissions).JobId);
            Assert.False(read.CanAdmitFirstRepair);
            Assert.False(read.Verified);
            Assert.False(read.AutomaticContinuationEnabled);
            Assert.Equal(cycle.Id, (await AdmitLineageAsync(client, url, request)).Id);
            using var denied = await client.PostAsJsonAsync(url + "/admit", request with { DecisionId = HexId.New() }, Token);
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);

            var observatoryUrl = $"/api/projects/{project.Value}/observatory/lineage-rechecks/{recheck.Id}/{receipt.LeaseId}";
            if (host.RoleObservationEnabled)
            {
                var historical = await client.GetFromJsonAsync<CodingAssistant.Application.Observatory.ObservatoryLineageReceipt>(observatoryUrl, Token);
                Assert.NotNull(historical);
                Assert.Equal(recheck.Id, historical.JobId);
                Assert.Equal(cycle.Id, historical.RepairJobId);
                Assert.Equal(receipt.LeaseId, historical.LeaseId);
                Assert.Equal(receipt.ResponseSha256, historical.ResponseSha256);
                Assert.Equal(convergence.Current.SourceSha256, historical.ChildSourceSha256);
                Assert.Equal(verdict, historical.Verdict);
                Assert.Equal(read.CoordinationHandoff?.Digest(), historical.Handoff?.ReceiptSha256);
                var raw = await client.GetStringAsync(observatoryUrl, Token);
                Assert.DoesNotContain(receipt.Rationale, raw, StringComparison.Ordinal);
                Assert.DoesNotContain(finding.Path, raw, StringComparison.Ordinal);
                using var deniedScope = await client.GetAsync($"/api/projects/{ProjectId.New().Value}/observatory/lineage-rechecks/{recheck.Id}/{receipt.LeaseId}", Token);
                Assert.Equal(HttpStatusCode.NotFound, deniedScope.StatusCode);
            }

            var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await factory.CreateDbContextAsync(Token);
            var lease = await db.InferenceLeases.SingleAsync(l => l.Id == receipt.LeaseId, Token);
            Assert.Equal(AgentRole.LeadSoftwareEngineer, lease.Role);
            Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
            Assert.Equal(convergence.Current.SourceSha256, lease.SourceSha256);
            Assert.Equal(Sha256Hex.Of(host.Chat.LineageRecheckReply).Value, lease.ResponseSha256);
            db.InferenceLeases.Remove(lease);
            await db.SaveChangesAsync(Token);
            if (host.RoleObservationEnabled)
            {
                using var absent = await client.GetAsync(observatoryUrl, Token);
                Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
            }

            var stale = await store.GetAsync(project, request.GrantId!, Token);
            Assert.False(stale.Current);
            Assert.Null(stale.Convergence);
            if (read.CoordinationHandoff is { } committed)
            {
                var revoked = await store.RevokeAsync(project, request.GrantId!,
                    new ChangeCollaborationRequest(read.Revision, read.ApprovalSha256,
                        "REVOKE LINEAGE REPAIR " + read.ApprovalSha256), Token);
                Assert.NotNull(revoked.RevokedUtc);
                var sessions = host.Services.GetRequiredService<ICollaborationStore>();
                var stopped = await sessions.GetAsync(project, committed.ChildSessionId, Token);
                Assert.Equal("Interrupted", stopped.State);
                Assert.False(stopped.Current);
            }
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LineageRecheckReply = originalRecheck;
        }
    }

    [Fact]
    public async Task Revoked_lineage_rejects_late_recheck_without_refund_or_continuation()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, _, request) = await PrepareLineageRepairAsync(project, run, client, 8);
        var gate = new ScriptedChat.ReplyGate();
        var originalEngineer = host.Chat.EngineerReply;
        host.Chat.EngineerReply = LineageRepairReply;
        host.Chat.LineageRecheckGate = gate;
        try
        {
            var cycle = await AdmitLineageAsync(client, LineageUrl(project, session), request);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
            var recheck = await AwaitLineageRecheckAsync(project, cycle.Id);
            var store = host.Services.GetRequiredService<ILineageRepairStore>();
            var current = await store.GetAsync(project, request.GrantId!, Token);
            var revoked = await store.RevokeAsync(project, request.GrantId!,
                new ChangeCollaborationRequest(current.Revision, current.ApprovalSha256, "REVOKE LINEAGE REPAIR " + current.ApprovalSha256), Token);
            Assert.NotNull(revoked.RevokedUtc);
            Assert.Single(revoked.Admissions);
            gate.Release.TrySetResult();
            var completed = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(recheck.Id), Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(JobState.Failed, completed.State);
            var saved = await host.Services.GetRequiredService<IRepairRecheckStore>().GetAsync(project, JobId.Parse(recheck.Id), Token);
            Assert.Null(saved.Findings);
            var after = await store.GetAsync(project, request.GrantId!, Token);
            Assert.False(after.Current);
            var convergence = after.Convergence!;
            Assert.Equal(7, convergence.RemainingAdmissions);
            Assert.Equal("Escalated", convergence.State);
        }
        finally
        {
            gate.Release.TrySetResult();
            host.Chat.LineageRecheckGate = null;
            host.Chat.EngineerReply = originalEngineer;
        }
    }

    [Fact]
    public async Task Revoked_lineage_refuses_late_source_commit_without_refunding_admission()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, _, request) = await PrepareLineageRepairAsync(project, run, client, 8);
        var before = await ReadSourceAsync(project, run);
        var gate = new ScriptedChat.ReplyGate();
        var original = host.Chat.EngineerReply;
        host.Chat.EngineerReply = LineageRepairReply;
        host.Chat.EngineerGate = gate;
        try
        {
            var cycle = await AdmitLineageAsync(client, LineageUrl(project, session), request);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
            var store = host.Services.GetRequiredService<IRepairCycleStore>();
            var jobId = JobId.Parse(cycle.Id);
            var work = await store.RequireWorkAsync(project, jobId, cycle.BindingSha256, Token);
            var responseHash = Sha256Hex.Of("lineage commit boundary fixture").Value;
            var lease = InferenceLease.Start(project, AgentRole.SoftwareEngineer,
                EngineeringRunState.ReferenceFor(cycle.RunId, RepairCycleBinding.WorkItemIdFor(request.ProposalId!)),
                work.Binding.ParentSourceSha256, work.Binding.Model, DateTimeOffset.UtcNow);
            lease.Observe(new ResponseObservation(work.Binding.ModelDigest, work.Binding.ModelDigest, responseHash));
            lease.Finish(InferenceLeaseState.ResponseAccepted, DateTimeOffset.UtcNow);
            var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using (var db = await factory.CreateDbContextAsync(Token))
            {
                db.InferenceLeases.Add(lease);
                await db.SaveChangesAsync(Token);
            }

            var authorities = host.Services.GetRequiredService<ILineageRepairStore>();
            var current = await authorities.GetAsync(project, request.GrantId!, Token);
            // Revoke without cancellation signalling to test the actual atomic write boundary.
            await authorities.RevokeAsync(project, request.GrantId!,
                new ChangeCollaborationRequest(current.Revision, current.ApprovalSha256, "REVOKE LINEAGE REPAIR " + current.ApprovalSha256), Token);
            var running = await store.GetAsync(project, jobId, Token);
            Assert.Equal("Running", running.RunStatus);
            Assert.False(running.SourceWriteAuthorized);
            var changes = new EngineeringChangeSet("Repair the notes listing.",
                [new EngineeringFileChange("index.html", "Browser entry point", RepairedIndex)], []);
            var refused = await Assert.ThrowsAsync<DomainException>(() =>
                store.CompleteAsync(project, jobId, cycle.BindingSha256, changes, responseHash, DateTimeOffset.UtcNow, Token));
            Assert.Equal(ErrorCode.DelegationNotAuthorized, refused.Error);
            await using (var db = await factory.CreateDbContextAsync(Token))
            {
                Assert.Empty(await db.EngineeringSourceWrites.Where(w => w.RunId == cycle.RunId).ToListAsync(Token));
                Assert.Empty(await db.AtlasLedger.Where(e => e.RunId == cycle.RunId).ToListAsync(Token));
            }

            gate.Release.TrySetResult();
            var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(jobId, Token)
                .WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(JobState.Failed, finished.State);
            var child = await ReadSourceAsync(project, cycle.RunId);
            Assert.False(child.State.HasReviewableSource);
            Assert.Equal(before.State.SourceFingerprint(), child.State.SourceFingerprint());
            var after = await authorities.GetAsync(project, request.GrantId!, Token);
            Assert.Single(after.Admissions);
            Assert.Equal(7, after.Convergence!.RemainingAdmissions);
            Assert.Null(await host.Services.GetRequiredService<IRepairRecheckStore>().LatestAsync(project, jobId, Token));
        }
        finally
        {
            gate.Release.TrySetResult();
            host.Chat.EngineerGate = null;
            host.Chat.EngineerReply = original;
        }
    }
}
