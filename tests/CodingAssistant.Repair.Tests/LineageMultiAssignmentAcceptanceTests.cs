using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class LineageMultiAssignmentAcceptanceTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    [Fact]
    public async Task Lineage_routes_progress_across_two_distinct_inherited_assignments_without_widening_authority()
    {
        const string originalScript = "const saved = [];";
        const string fixedScript = "const saved = JSON.parse(localStorage.getItem('notes') || '[]');";
        var (project, run, _) = await SeedAsync(
            html: "<!doctype html><html><body><h1>Notes</h1><script src='app.js'></script></body></html>",
            extraFiles: [new EngineeringFileChange("app.js", "Note storage", originalScript)], separateAssignments: true);
        using var client = host.CreateAuthenticatedClient();
        var originalLead = host.Chat.LeadReply;
        var originalEngineer = host.Chat.EngineerReply;
        var originalDecision = host.Chat.DecisionReply;
        var originalRecheck = host.Chat.LineageRecheckReply;
        var gate = new ScriptedChat.ReplyGate();
        try
        {
            var scriptFinding = RepairLeadFinding.Replace("index.html", "app.js", StringComparison.Ordinal)
                .Replace("<h1>Notes</h1>", originalScript, StringComparison.Ordinal);
            host.Chat.LeadFileReplies["app.js"] = scriptFinding;
            var (session, authority, request) = await PrepareLineageRepairAsync(project, run, client, 3,
                RepairLeadFinding, approvedPaths: ["index.html", "app.js"]);
            Assert.Equal(2, authority.Approval.InitialConcerns.Count);
            var adaptive = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project}/adaptive-work-plan", Token);
            Assert.Equal(run, Field(adaptive, "runId"));
            Assert.Equal(session.Binding.PlanSha256, Field(adaptive, "planSha256"));
            Assert.Equal(0, adaptive.GetProperty("operationalGraph").GetProperty("revision").GetInt32());
            var planReference = Assert.Single(adaptive.GetProperty("remediationPlans").EnumerateArray());
            Assert.Equal(request.ProposalId, Field(planReference, "proposalId"));
            Assert.Equal(JsonValueKind.Object, planReference.GetProperty("remediation").ValueKind);
            Assert.False(adaptive.GetProperty("approvedPlanChanged").GetBoolean());
            Assert.False(adaptive.GetProperty("sourceWriteAuthorized").GetBoolean());
            var before = await ReadSourceAsync(project, run);
            var pageTask = before.State.Sources.Single(f => f.Path == "index.html").LastWorkItemId;
            var originalStorage = before.State.Sources.Single(f => f.Path == "app.js");
            var storageTask = originalStorage.LastWorkItemId;
            Assert.Equal(originalScript + "\n", originalStorage.Content);
            Assert.NotEqual(pageTask, storageTask);

            host.Chat.LeadReply = originalLead;
            host.Chat.EngineerReply = OperationalRepairReply("<h1>Saved notes</h1><script src='app.js'></script>");
            host.Chat.LineageRecheckReply = """
                {"verdict":"Addressed","rationale":"The cited source construct is absent from the changed file."}
                """;
            host.Chat.DecisionReply = """
                {"toAgent":"ProductOwner","kind":"RepairRequested","summary":"Repair the outstanding note storage concern in its original work assignment.","requestedRole":"SoftwareEngineer"}
                """;
            host.Chat.DecisionGate = gate;
            var calls = host.Chat.EngineerCalls;
            var first = await AdmitLineageAsync(client, LineageUrl(project, session), request);
            await gate.Entered.Task.WaitAsync(TestLimits.Stuck, Token);
            var store = host.Services.GetRequiredService<ILineageRepairStore>();
            var pending = await store.GetAsync(project, request.GrantId!, Token);
            Assert.True(pending.Current);
            Assert.Equal("app.js", Assert.Single(pending.Convergence!.OpenConcerns).Path);
            var jobStore = host.Services.GetRequiredService<IJobStore>();
            var job = await jobStore.FindAsync(JobId.Parse(pending.Continuation!.DecisionId), Token);
            var intent = JsonSerializer.Deserialize<CollaborationDecisionBinding>(job!.PayloadJson,
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Continuation!;
            Assert.Equal(storageTask, intent.WorkItemId);
            Assert.Equal(run, intent.AssignmentRunId);
            Assert.Equal(["app.js"], intent.Paths);
            Assert.Null(intent.AdditionalConcerns);
            var firstSource = await ReadSourceAsync(project, first.RunId);
            var inheritedStorage = firstSource.State.Sources.Single(f => f.Path == "app.js");
            Assert.Equal(originalStorage.Content, inheritedStorage.Content);
            Assert.Equal(originalStorage.Sha256, inheritedStorage.Sha256);

            host.Chat.EngineerReply = JsonSerializer.Serialize(new
            {
                summary = "Correct note storage without modifying the entry page.",
                files = new[] { new { path = "app.js", purpose = "Note storage", content = fixedScript } },
                verificationNotes = new[] { "Check persistence after a page reload." },
            });
            gate.Release.TrySetResult();
            var terminal = await AwaitLineageStateAsync(store, project, request.GrantId!,
                v => v.Convergence?.State == "StaticConcernsAddressed" && v.Admissions.Count == 2);
            Assert.Equal(1, terminal.Convergence!.RemainingAdmissions);
            Assert.Equal(calls + 2, host.Chat.EngineerCalls);
            var final = await ReadSourceAsync(project, terminal.Admissions[^1].ChildRunId);
            var repairedStorage = final.State.Sources.Single(f => f.Path == "app.js");
            Assert.Equal(fixedScript + "\n", repairedStorage.Content);
            Assert.Equal(Sha256Hex.Of(fixedScript + "\n").Value, repairedStorage.Sha256);
            Assert.Equal(firstSource.State.Sources.Single(f => f.Path == "index.html").Sha256,
                final.State.Sources.Single(f => f.Path == "index.html").Sha256);
            var history = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project}/repair-cycles", Token);
            var rows = history.GetProperty("cycles").EnumerateArray().ToArray();
            Assert.Equal(2, rows.Length);
            Assert.Equal(terminal.Admissions[^1].JobId, Field(rows[0], "id"));
            Assert.Equal(first.Id, Field(rows[1], "id"));
            Assert.All(rows, row => Assert.False(row.GetProperty("verified").GetBoolean()));
            var progress = await client.GetFromJsonAsync<JsonElement>(
                $"/api/projects/{project}/engineering-runs/{first.RunId}/repair-progress", Token);
            Assert.Equal(first.RunId, Field(progress, "runId"));
            Assert.False(progress.GetProperty("currentSource").GetBoolean());
            Assert.Equal(first.Id, Field(Assert.Single(progress.GetProperty("attempts").EnumerateArray()), "jobId"));
            Assert.Equal(1, progress.GetProperty("convergence").GetProperty("consumedAdmissions").GetInt32());
            Assert.False(progress.GetProperty("sourceWriteAuthorized").GetBoolean());
            var finalProgress = await client.GetFromJsonAsync<JsonElement>(
                $"/api/projects/{project}/engineering-runs/{final.State.Run.Id}/repair-progress", Token);
            Assert.Equal(2, finalProgress.GetProperty("attempts").GetArrayLength());
            Assert.Equal("StaticConcernsAddressed", Field(finalProgress.GetProperty("convergence"), "state"));
            Assert.False(finalProgress.GetProperty("verified").GetBoolean());
            var team = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project}/upfront-team-authorization", Token);
            var approval = team.GetProperty("authorization");
            var reference = Assert.Single(approval.GetProperty("authorizations").EnumerateArray());
            Assert.Equal(authority.ApprovalSha256, Field(reference, "bindingSha256"));
            Assert.Equal(2, reference.GetProperty("consumedAdmissions").GetInt32());
            Assert.Equal(3, reference.GetProperty("maxAdmissions").GetInt32());
            Assert.False(approval.GetProperty("sourceWriteAuthorized").GetBoolean());
            var nextSession = new StartCollaborationRequest(HexId.New(), final.State.Run.Id, new string('a', 64), "START " + new string('a', 64));
            using var competing = await client.PostAsJsonAsync(RepairUrl(project) + "/" + terminal.Admissions[^1].JobId +
                "/resume-collaboration", nextSession, Token);
            Assert.Equal(System.Net.HttpStatusCode.Conflict, competing.StatusCode);
            var delivery = await client.GetFromJsonAsync<JsonElement>(DeliveryUrl(project), Token);
            var lineage = delivery.GetProperty("repairLineage");
            Assert.Equal("StaticConcernsAddressed", Field(lineage, "state"));
            Assert.Equal(2, lineage.GetProperty("consumedAdmissions").GetInt32());
            Assert.Equal(2, lineage.GetProperty("repairs").GetArrayLength());
            Assert.Equal(final.State.Run.Id, Field(delivery, "runId"));
            Assert.False(delivery.GetProperty("verified").GetBoolean());
            Assert.False(delivery.GetProperty("deliveryAllowed").GetBoolean());
            Assert.Contains("INDEPENDENT_REVIEWS_REQUIRED", delivery.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()));
        }
        finally
        {
            gate.Release.TrySetResult();
            host.Chat.DecisionGate = null;
            host.Chat.LeadFileReplies.Clear();
            host.Chat.LeadReply = originalLead;
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.DecisionReply = originalDecision;
            host.Chat.LineageRecheckReply = originalRecheck;
        }
    }
}
