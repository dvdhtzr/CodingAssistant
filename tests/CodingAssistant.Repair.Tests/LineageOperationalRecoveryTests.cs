using System.Net;
using System.Net.Http.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class LineageOperationalRecoveryTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Startup_recovery_interrupts_child_decision_or_second_repair_without_replay_or_refund(bool duringRepair)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var (session, authority, request) = await PrepareLineageRepairAsync(project, run, client, 8);
        var originalEngineer = host.Chat.EngineerReply;
        var originalLead = host.Chat.LeadReply;
        var originalDecision = host.Chat.DecisionReply;
        var originalRecheck = host.Chat.LineageRecheckReply;
        var decisionGate = new ScriptedChat.ReplyGate();
        var engineerGate = new ScriptedChat.ReplyGate();
        var store = host.Services.GetRequiredService<ILineageRepairStore>();
        var id = request.GrantId!;
        try
        {
            host.Chat.EngineerReply = ScopedRepairReply;
            host.Chat.LeadReply = RepairLeadFinding;
            host.Chat.LineageRecheckReply = ResidualLineageRecheck;
            host.Chat.DecisionGate = decisionGate;
            var calls = host.Chat.EngineerCalls;
            var decisions = host.Chat.DecisionCalls;
            var first = await AdmitLineageAsync(client, LineageUrl(project, session), request);
            await decisionGate.Entered.Task.WaitAsync(TestLimits.Stuck, Token);
            var pending = await store.GetAsync(project, id, Token);
            var handoff = pending.CoordinationHandoff!;
            var jobs = host.Services.GetRequiredService<JobRunner>();
            var jobId = JobId.Parse(pending.Continuation!.DecisionId);
            string? childRun = null;
            host.Chat.DecisionReply = """
                {"toAgent":"ProductOwner","kind":"RepairRequested","summary":"Correct the exact outstanding listing concern.","requestedRole":"SoftwareEngineer"}
                """;
            if (duringRepair)
            {
                host.Chat.EngineerReply = LineageRepairReply;
                host.Chat.EngineerGate = engineerGate;
                decisionGate.Release.TrySetResult();
                await engineerGate.Entered.Task.WaitAsync(TestLimits.Stuck, Token);
                pending = await store.GetAsync(project, id, Token);
                jobId = JobId.Parse(pending.Admissions[^1].JobId);
                childRun = pending.Admissions[^1].ChildRunId;
            }

            // Competing grant/lineage authority cannot be opened on a child epoch, even while its
            // own repair decision is active. A distinct owner-authorized project operation is not fabricated.
            var childUrl = CollaborationUrl(project) + "/" + handoff.ChildSessionId;
            using var competing = await client.PostAsJsonAsync(childUrl + "/lineage-repair/preview",
                new LineageRepairRequest(HexId.New(), request.ProposalId, request.ProposalSha256, request.TriageSha256,
                    request.TriageRevision, ["index.html"], 8), Token);
            Assert.Equal(HttpStatusCode.Conflict, competing.StatusCode);

            // Invoke the same durable recovery operations as startup, with the provider deliberately held.
            await jobs.RecoverAsync(Token);
            await host.Services.GetRequiredService<InferenceGate>().RecoverAsync(Token);
            await host.Services.GetRequiredService<EngineeringService>().RecoverAsync(Token);
            await host.Services.GetRequiredService<LeadReviewService>().RecoverAsync(Token);
            var sessions = host.Services.GetRequiredService<ICollaborationStore>();
            await sessions.RecoverAsync(Token);
            var jobStore = host.Services.GetRequiredService<IJobStore>();
            Assert.Equal(JobState.Interrupted, (await jobStore.FindAsync(jobId, Token))!.State);
            var stopped = await sessions.GetAsync(project, handoff.ChildSessionId, Token);
            Assert.Equal("Interrupted", stopped.State);
            Assert.False(stopped.Current);
            var recovered = await store.GetAsync(project, id, Token);
            Assert.Equal(duringRepair ? 2 : 1, recovered.Admissions.Count);
            Assert.Equal(authority.ApprovalSha256, recovered.ApprovalSha256);
            Assert.False(recovered.Current);
            Assert.False(recovered.AutomaticContinuationEnabled);

            decisionGate.Release.TrySetResult();
            engineerGate.Release.TrySetResult();
            if (childRun is not null)
            {
                await WaitForCycleStoppedAsync(client, project, jobId.Value);
            }

            var finished = await jobs.WaitAsync(jobId, Token).WaitAsync(TestLimits.Stuck, Token);
            Assert.NotEqual(JobState.Succeeded, finished.State);
            var after = await store.GetAsync(project, id, Token);
            Assert.Equal(recovered.Admissions, after.Admissions);
            Assert.False(after.AutomaticContinuationEnabled);
            Assert.Equal(calls + (duringRepair ? 2 : 1), host.Chat.EngineerCalls);
            Assert.Equal(decisions + 1, host.Chat.DecisionCalls);
            var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await factory.CreateDbContextAsync(Token);
            Assert.Equal(duringRepair ? 3 : 2, await db.EngineeringRuns.CountAsync(r => r.ProjectId == project, Token));
            if (childRun is not null)
            {
                Assert.Empty(await db.EngineeringSourceWrites.Where(w => w.RunId == childRun).ToListAsync(Token));
                Assert.Equal((await ReadSourceAsync(project, first.RunId)).State.SourceFingerprint(),
                    (await ReadSourceAsync(project, childRun)).State.SourceFingerprint());
            }

            // Explicit owner resume changes the epoch revision; it must not resurrect an old decision.
            if (!duringRepair)
            {
                var resumed = await sessions.ResumeAsync(project, handoff.ChildSessionId,
                    new ChangeCollaborationRequest(stopped.Revision, stopped.BindingSha256, "RESUME " + stopped.BindingSha256), Token);
                Assert.True(resumed.Revision > stopped.Revision);
                Assert.False((await store.GetAsync(project, id, Token)).AutomaticContinuationEnabled);
            }
        }
        finally
        {
            decisionGate.Release.TrySetResult();
            engineerGate.Release.TrySetResult();
            host.Chat.DecisionGate = null;
            host.Chat.EngineerGate = null;
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LeadReply = originalLead;
            host.Chat.DecisionReply = originalDecision;
            host.Chat.LineageRecheckReply = originalRecheck;
        }
    }
}
