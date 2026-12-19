using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string TwoLeadConcerns = """
        {"disposition":"ChangesRequested","summary":"Two static concerns about the notes entry page.",
         "findings":[{"severity":"Major","category":"Correctness","path":"index.html","line":1,
          "evidence":"<h1>Notes</h1>","impact":"The page may not list saved notes.",
          "resolution":"Inspect the listing logic.","verification":"Check rendering of a saved note."},
          {"severity":"Major","category":"Correctness","path":"index.html","line":1,
          "evidence":"<p>Empty listing</p>","impact":"The placeholder may be misleading.",
          "resolution":"Remove the placeholder.","verification":"Inspect the listing placeholder."}]}
        """;

    private static string OperationalRepairReply(string body) =>
        LineageRepairReply.Replace("<h1>Saved notes</h1><p>Repaired listing</p>", body, StringComparison.Ordinal);

    [Theory]
    [InlineData(3)]
    [InlineData(2)]
    public async Task Opted_in_serial_proposals_carry_remaining_concerns_through_three_cycles_or_budget_stop(int budget)
    {
        var (project, run, _) = await SeedAsync(html: "<!doctype html><html><body><h1>Notes</h1><p>Empty listing</p><p>QA concern</p></body></html>");
        using var client = host.CreateAuthenticatedClient();
        var (session, authority, request) = await PrepareLineageRepairAsync(project, run, client, budget,
            TwoLeadConcerns, allowAdditionalConcerns: true);
        Assert.True(authority.Approval.Scope.AllowInScopeAdditionalConcerns);
        Assert.Equal(2, authority.Approval.InitialConcerns.Count);
        var originalEngineer = host.Chat.EngineerReply;
        var originalRecheck = host.Chat.LineageRecheckReply;
        var originalLead = host.Chat.LeadReply;
        var originalQa = host.Chat.QaReply;
        var originalDecision = host.Chat.DecisionReply;
        var firstDecision = new ScriptedChat.ReplyGate();
        var secondDecision = new ScriptedChat.ReplyGate();
        var secondEngineer = new ScriptedChat.ReplyGate();
        var store = host.Services.GetRequiredService<ILineageRepairStore>();
        var jobs = host.Services.GetRequiredService<IJobStore>();
        var id = request.GrantId!;
        try
        {
            host.Chat.EngineerReply = OperationalRepairReply("<h1>Notes</h1><p>QA concern</p>");
            host.Chat.LeadReply = RepairLeadFinding;
            host.Chat.QaReply = RepairQaFinding.Replace("<h1>Notes</h1>", "<p>QA concern</p>", StringComparison.Ordinal);
            host.Chat.LineageRecheckReply = """
                {"verdict":"Addressed","rationale":"The exact cited construct was removed in the repaired source."}
                """;
            host.Chat.DecisionReply = """
                {"toAgent":"ProductOwner","kind":"RepairRequested","summary":"Repair the selected classified concern in the exact approved work package.","requestedRole":"SoftwareEngineer"}
                """;
            host.Chat.DecisionGate = firstDecision;
            var calls = host.Chat.EngineerCalls;
            var first = await AdmitLineageAsync(client, LineageUrl(project, session), request);
            await firstDecision.Entered.Task.WaitAsync(TimeSpan.FromSeconds(90), Token);
            var pending = await store.GetAsync(project, id, Token);
            Assert.True(pending.Current);
            Assert.Equal(RepairStrategies.Primary, pending.Convergence!.NextStrategy);
            Assert.Single(pending.Convergence.OpenConcerns);
            var firstHandoff = pending.CoordinationHandoff!;
            var decisionId = JobId.Parse(pending.Continuation!.DecisionId);
            var decision = await jobs.FindAsync(decisionId, Token);
            var intent = JsonSerializer.Deserialize<CollaborationDecisionBinding>(decision!.PayloadJson,
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Continuation!;
            var additional = Assert.Single(intent.AdditionalConcerns!);
            Assert.Equal("index.html", additional.Path);
            Assert.DoesNotContain(additional, pending.Convergence.OpenConcerns);
            Assert.Equal(2, pending.ChildInvestigation!.Plans.Count);

            host.Chat.EngineerReply = OperationalRepairReply("<h1>Saved notes</h1><p>QA concern</p>");
            host.Chat.EngineerGate = secondEngineer;
            host.Chat.LeadReply = originalLead;
            host.Chat.DecisionGate = secondDecision;
            firstDecision.Release.TrySetResult();
            await secondEngineer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(90), Token);
            var inFlight = await store.GetAsync(project, id, Token);
            Assert.Equal(2, inFlight.Admissions.Count);
            var second = inFlight.Admissions[^1];
            var secondJob = await jobs.FindAsync(JobId.Parse(second.JobId), Token);
            var binding = JsonSerializer.Deserialize<RepairCycleJob>(secondJob!.PayloadJson,
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Binding;
            var exact = new DelegatedRepairRequest(id, authority.ApprovalSha256, decisionId.Value, intent.ProposalId,
                intent.ProposalSha256, intent.TriageSha256, intent.TriageRevision, intent.Paths, true);
            var cycles = host.Services.GetRequiredService<IRepairCycleStore>();
            // Simultaneous exact replays of the consumed admission cannot allocate another job or budget slot.
            var replays = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => cycles.AdmitDelegatedAsync(project,
                second.SessionId, exact, binding.Model, binding.ModelDigest, DateTimeOffset.UtcNow, Token)));
            Assert.All(replays, replay =>
            {
                Assert.False(replay.Created);
                Assert.Equal(second.JobId, replay.Cycle.Value);
            });
            await Assert.ThrowsAsync<DomainException>(() => cycles.AdmitDelegatedAsync(project, second.SessionId,
                exact with { DecisionId = HexId.New() }, binding.Model, binding.ModelDigest, DateTimeOffset.UtcNow, Token));
            Assert.Equal(2, (await store.GetAsync(project, id, Token)).Admissions.Count);
            Assert.Equal(calls + 2, host.Chat.EngineerCalls);
            host.Chat.EngineerGate = null;
            secondEngineer.Release.TrySetResult();

            if (budget == 3)
            {
                await secondDecision.Entered.Task.WaitAsync(TimeSpan.FromSeconds(90), Token);
                var next = await store.GetAsync(project, id, Token);
                Assert.True(next.Current);
                Assert.Equal(additional, Assert.Single(next.Convergence!.OpenConcerns));
                Assert.Equal(RepairStrategies.Alternate, next.Convergence.NextStrategy);
                Assert.Equal(firstHandoff.ChildSessionId, next.CoordinationHandoff!.PreviousSessionId);
                Assert.Equal(2, next.CoordinationHandoff.Admission);
                var nextDecision = await jobs.FindAsync(JobId.Parse(next.Continuation!.DecisionId), Token);
                var nextIntent = JsonSerializer.Deserialize<CollaborationDecisionBinding>(nextDecision!.PayloadJson,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Continuation!;
                Assert.Null(nextIntent.AdditionalConcerns);
                Assert.NotEqual(intent.ProposalId, nextIntent.ProposalId);
                Assert.Equal(3, nextIntent.Admission);
                host.Chat.EngineerReply = LineageRepairReply;
                secondDecision.Release.TrySetResult();
            }

            var terminal = budget == 3 ? "StaticConcernsAddressed" : "Escalated";
            var result = await AwaitLineageStateAsync(store, project, id, v => v.Convergence?.State == terminal &&
                v.Admissions.Count == budget);
            Assert.Equal(authority.ApprovalSha256, result.ApprovalSha256);
            Assert.Equal(0, result.Convergence!.RemainingAdmissions);
            Assert.Equal(budget == 3 ? 0 : 1, result.Convergence.OpenConcerns.Count);
            if (budget == 2)
            {
                Assert.Equal("BudgetExhausted", result.Convergence.Reason);
                Assert.Equal(additional, Assert.Single(result.Convergence.OpenConcerns));
            }

            Assert.False(result.Verified);
            Assert.False(result.ExecutionEnabled);
            Assert.False(result.AutomaticContinuationEnabled);
            Assert.Equal(calls + budget, host.Chat.EngineerCalls);
            var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await factory.CreateDbContextAsync(Token);
            Assert.Equal(budget + 1, await db.EngineeringRuns.CountAsync(r => r.ProjectId == project, Token));
            Assert.Equal(budget - 1, await db.LineageCoordinationEpochs.CountAsync(e => e.ProjectId == project, Token));
            Assert.Equal(first.RunId, result.Admissions[1].ParentRunId);
            foreach (var admission in result.Admissions)
            {
                Assert.Single(await db.EngineeringSourceWrites.Where(w => w.RunId == admission.ChildRunId).ToListAsync(Token));
            }

            if (budget == 3)
            {
                var lastJob = await jobs.FindAsync(JobId.Parse(result.Admissions[^1].JobId), Token);
                var lastBinding = JsonSerializer.Deserialize<RepairCycleJob>(lastJob!.PayloadJson,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Binding;
                Assert.Equal("QaEngineer", lastBinding.Origin);
                Assert.Equal(RepairStrategies.Alternate, result.Admissions[^1].Strategy);
            }
        }
        finally
        {
            firstDecision.Release.TrySetResult();
            secondDecision.Release.TrySetResult();
            secondEngineer.Release.TrySetResult();
            host.Chat.DecisionGate = null;
            host.Chat.EngineerGate = null;
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LineageRecheckReply = originalRecheck;
            host.Chat.LeadReply = originalLead;
            host.Chat.QaReply = originalQa;
            host.Chat.DecisionReply = originalDecision;
        }
    }
}
