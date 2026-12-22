using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static async Task<LineageRepairView> AwaitLineageStateAsync(ILineageRepairStore store, ProjectId project,
        string id, Func<LineageRepairView, bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        LineageRepairView? last = null;
        try
        {
            while (true)
            {
                last = await store.GetAsync(project, id, timeout.Token);
                if (condition(last))
                {
                    return last;
                }

                if (last.Refusal is not null)
                {
                    Assert.Fail($"Lineage refused: {last.Refusal}; convergence: {last.Convergence?.State}");
                }

                await Task.Delay(50, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new InvalidOperationException($"Lineage timed out: {last?.Convergence?.State}; " +
                $"investigation: {last?.ChildInvestigation?.State}; continuation: {last?.Continuation}; admissions: {last?.Admissions.Count}.");
        }
    }

    [Theory]
    [InlineData("Addressed", "StaticConcernsAddressed", false)]
    [InlineData("NotAddressed", "Escalated", false)]
    [InlineData("Decline", "Ready", false)]
    [InlineData("Malformed", "Ready", false)]
    [InlineData("DeclineWithExample", "Ready", false)]
    [InlineData("Revoke", "Escalated", false)]
    [InlineData("Addressed", "StaticConcernsAddressed", true)]
    [InlineData("NotAddressed", "Escalated", true)]
    public async Task Bounded_lineage_automatically_coordinates_and_admits_an_exact_second_repair_or_stops(
        string outcome, string terminal, bool quality)
    {
        var outline = quality ? PlanningScenario.Outline with
        {
            TestStrategy = [.. PlanningScenario.Outline.TestStrategy, EngineeringSourceQuality.PlanMarker],
        } : null;
        var (project, run, _) = await SeedAsync(outline: outline);
        using var client = host.CreateAuthenticatedClient();
        var (session, authority, request) = await PrepareLineageRepairAsync(project, run, client, 8);
        var originalEngineer = host.Chat.EngineerReply;
        var originalRecheck = host.Chat.LineageRecheckReply;
        var originalLead = host.Chat.LeadReply;
        var originalDecision = host.Chat.DecisionReply;
        var decisionGate = new ScriptedChat.ReplyGate();
        var engineerGate = new ScriptedChat.ReplyGate();
        var store = host.Services.GetRequiredService<ILineageRepairStore>();
        var id = request.GrantId!;
        try
        {
            // First repair changes source but preserves the cited concern literally. Its deterministic
            // recheck gate cannot declare it addressed. The fresh Lead review reports the same concern.
            host.Chat.EngineerReply = ScopedRepairReply;
            host.Chat.LeadReply = RepairLeadFinding;
            host.Chat.LineageRecheckReply = ResidualLineageRecheck;
            host.Chat.DecisionGate = decisionGate;
            var calls = host.Chat.EngineerCalls;
            var decisionCalls = host.Chat.DecisionCalls;
            var first = await AdmitLineageAsync(client, LineageUrl(project, session), request);
            await decisionGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(90), Token);
            var pending = await store.GetAsync(project, id, Token);
            Assert.True(pending.Current);
            Assert.True(pending.AutomaticContinuationEnabled);
            Assert.Equal("DecisionInFlight", pending.Continuation!.State);
            Assert.Single(pending.Admissions);
            Assert.Equal(7, pending.Convergence!.RemainingAdmissions);
            Assert.Equal("Alternate", pending.Convergence.NextStrategy);
            Assert.Equal(calls + 1, host.Chat.EngineerCalls);
            Assert.Equal(decisionCalls + 1, host.Chat.DecisionCalls);
            var handoff = pending.CoordinationHandoff!;
            var decisionId = JobId.Parse(pending.Continuation.DecisionId);
            var jobs = host.Services.GetRequiredService<IJobStore>();
            var decision = await jobs.FindAsync(decisionId, Token);
            var payload = JsonSerializer.Deserialize<CollaborationDecisionBinding>(decision!.PayloadJson,
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var intent = Assert.IsType<LineageContinuationIntent>(payload.Continuation);
            Assert.Equal(handoff.Digest(), intent.HandoffSha256);
            Assert.Equal(authority.ApprovalSha256, intent.AuthorizationSha256);
            Assert.Equal(2, intent.Admission);
            Assert.Equal(first.RunId, payload.Context.RunId);
            Assert.Equal(run, intent.AssignmentRunId);
            Assert.Equal(["index.html"], intent.Paths);

            host.Chat.EngineerReply = outcome == "NotAddressed"
                ? ScopedRepairReply.Replace("Repaired listing", "Second listing attempt", StringComparison.Ordinal)
                : LineageRepairReply;
            host.Chat.LineageRecheckReply = """
                {"verdict":"Addressed","rationale":"The cited static concern is addressed in the saved source."}
                """;
            host.Chat.DecisionReply = outcome switch
            {
                "Decline" => """{"toAgent":"ProductOwner","kind":"BlockerRaised","summary":"The concern needs additional independent evidence."}""",
                "Malformed" => """{"toAgent":"SoftwareEngineer","kind":"RepairRequested","summary":"Attempting to invent approval.","ownerAuthorized":true}""",
                // The model refuses in words and shows the request it is not making. That must never start a repair.
                "DeclineWithExample" => """
                    I decline this repair because the evidence is insufficient. A request would have been
                    {"toAgent":"ProductOwner","kind":"RepairRequested","summary":"Repair the exact residual listing concern.","requestedRole":"SoftwareEngineer"}
                    but I am not making it.
                    """,
                _ => """{"toAgent":"ProductOwner","kind":"RepairRequested","summary":"Repair the exact residual listing concern within the approved scope.","requestedRole":"SoftwareEngineer"}""",
            };
            if (outcome == "Revoke")
            {
                host.Chat.EngineerGate = engineerGate;
            }

            decisionGate.Release.TrySetResult();
            if (outcome == "Revoke")
            {
                await engineerGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(90), Token);
                var inFlight = await store.GetAsync(project, id, Token);
                Assert.Equal(2, inFlight.Admissions.Count);
                Assert.Equal(6, inFlight.Convergence!.RemainingAdmissions);
                await store.RevokeAsync(project, id, new ChangeCollaborationRequest(inFlight.Revision,
                    inFlight.ApprovalSha256, "REVOKE LINEAGE REPAIR " + inFlight.ApprovalSha256), Token);
                engineerGate.Release.TrySetResult();
                var stopped = await host.Services.GetRequiredService<JobRunner>().WaitAsync(
                    JobId.Parse(inFlight.Admissions[^1].JobId), Token).WaitAsync(TimeSpan.FromSeconds(60), Token);
                Assert.Equal(JobState.Failed, stopped.State);
            }

            var noRepair = outcome is "Decline" or "Malformed" or "DeclineWithExample";
            var result = await AwaitLineageStateAsync(store, project, id, v => v.Convergence?.State == terminal &&
                (noRepair ? v.Continuation?.State == "Escalated" : v.Admissions.Count == 2));
            Assert.Equal(authority.ApprovalSha256, result.ApprovalSha256);
            Assert.Equal(noRepair ? 1 : 2, result.Admissions.Count);
            Assert.Equal(noRepair ? 7 : 6, result.Convergence!.RemainingAdmissions);
            Assert.False(result.SourceWriteAuthorized);
            Assert.False(result.Verified);
            Assert.False(result.ExecutionEnabled);
            Assert.False(result.AutomaticContinuationEnabled);
            Assert.Equal(noRepair ? calls + 1 : calls + 2, host.Chat.EngineerCalls);
            if (outcome == "NotAddressed")
            {
                Assert.Equal(nameof(RepairEscalationReason.NoProgressAfterStrategyChange), result.Convergence.Reason);
            }
            else if (outcome == "Decline")
            {
                Assert.Equal("TechnicalLeadDeclinedRepair", result.Continuation!.Reason);
            }
            else if (outcome is "Malformed" or "DeclineWithExample")
            {
                // The host stopped the lineage; the model never answered usably.
                Assert.Equal("ModelRepliesRejected", result.Continuation!.Reason);
            }

            var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await factory.CreateDbContextAsync(Token);
            Assert.Equal(noRepair ? 2 : 3, await db.EngineeringRuns.CountAsync(r => r.ProjectId == project, Token));
            if (!noRepair)
            {
                var second = result.Admissions[^1];
                Assert.Equal(first.RunId, second.ParentRunId);
                Assert.Equal(handoff.ChildSessionId, second.SessionId);
                Assert.Equal("Alternate", second.Strategy);
                var secondJob = await jobs.FindAsync(JobId.Parse(second.JobId), Token);
                var binding = JsonSerializer.Deserialize<RepairCycleJob>(secondJob!.PayloadJson,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Binding;
                Assert.Equal(decisionId.Value, binding.DelegatedOrigin!.DecisionId);
                Assert.Equal(2, binding.DelegatedOrigin.Lineage!.Admission);
                Assert.Equal(intent.ProposalId, binding.ProposalId);
                Assert.Equal(handoff.Child.SourceSha256, binding.ParentSourceSha256);
                var writes = await db.EngineeringSourceWrites.Where(w => w.RunId == second.ChildRunId).ToListAsync(Token);
                Assert.Equal(outcome == "Revoke" ? 0 : 1, writes.Count);
                if (outcome != "Revoke")
                {
                    Assert.Equal(JobState.Succeeded, secondJob.State);
                    var replay = await store.GetAsync(project, id, Token);
                    Assert.Equal(result.Admissions, replay.Admissions);
                    var cycles = host.Services.GetRequiredService<IRepairCycleStore>();
                    var again = await cycles.AdmitDelegatedAsync(project, second.SessionId,
                        new(id, authority.ApprovalSha256, decisionId.Value, intent.ProposalId, intent.ProposalSha256,
                            intent.TriageSha256, intent.TriageRevision, intent.Paths, true), binding.Model,
                        binding.ModelDigest, DateTimeOffset.UtcNow, Token);
                    Assert.False(again.Created);
                    Assert.Equal(second.JobId, again.Cycle.Value);
                }
            }
        }
        finally
        {
            decisionGate.Release.TrySetResult();
            engineerGate.Release.TrySetResult();
            host.Chat.DecisionGate = null;
            host.Chat.EngineerGate = null;
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LineageRecheckReply = originalRecheck;
            host.Chat.LeadReply = originalLead;
            host.Chat.DecisionReply = originalDecision;
        }
    }
}
