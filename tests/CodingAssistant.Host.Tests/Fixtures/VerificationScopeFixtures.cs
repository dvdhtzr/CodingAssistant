using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

// Fixtures only, no tests: this file is also compiled into CodingAssistant.Campaigns.Tests,
// so a test added here would run twice.
public abstract partial class VerificationScopeFixture(TestHost testHost) : IClassFixture<TestHost>
{
    // Lower case because the campaign files, which must not change, use this name.
    private protected readonly TestHost host = testHost;

    // Used by VerificationScopeTests

    private protected static CancellationToken Token => TestContext.Current.CancellationToken;

    private protected static string Field(JsonElement value, string name) => value.GetProperty(name).GetString()!;

    private protected async Task<(ProjectId Project, string Run, string Lease)> SeedAsync(bool proven = true, string html = "<!doctype html><html><body><h1>Notes</h1></body></html>",
        IReadOnlyList<EngineeringFileChange>? extraFiles = null, bool separateAssignments = false,
        ImplementationOutline? outline = null, string? sourceModel = null)
    {
        var project = await host.SeedProjectAsync();
        var now = DateTimeOffset.UtcNow;
        var interview = PlanningScenario.ApprovedInterview(project.Id, now);
        var planning = new PlanningState(project.Id, interview.ApprovedSpecification, [], []);
        if (outline is null)
        {
            PlanningScenario.ApprovedPlan(planning, now);
        }
        else
        {
            PlanningScenario.Approved(planning, now);
            var spec = planning.Specification!;
            var plan = planning.ProposePlan(0, spec.Version, spec.Sha256, planning.Architecture.Sha256, PlanningScenario.Model, outline, now);
            planning.ApprovePlan(plan.Revision, plan.PlanSha256, "APPROVE " + plan.PlanSha256, now);
        }

        var engineerModel = sourceModel ?? PlanningScenario.Model;
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var context = await factory.CreateDbContextAsync(Token))
        {
            context.AddRange(interview.Added);
            context.AddRange(planning.Added);
            await context.SaveChangesAsync(Token);
        }

        var store = host.Services.GetRequiredService<Application.Engineering.IEngineeringStore>();
        var admitted = await store.AdmitAsync(project.Id, a => Task.FromResult(
            EngineeringRunState.Admit(a.Planning, engineerModel, now)), Token);
        string firstLease = "";
        foreach (var (item, ordinal) in planning.LatestPlan!.Outline.Tasks.Select((item, ordinal) => (item, ordinal)))
        {
            var snapshot = await store.LoadAsync(project.Id, admitted.Run.Id, Token);
            var response = Sha256Hex.Of("response:" + item.Id).Value;
            var lease = InferenceLease.Start(project.Id, AgentRole.SoftwareEngineer,
                EngineeringRunState.ReferenceFor(admitted.Run.Id, item.Id), snapshot.SourceFingerprint(), engineerModel, now);
            lease.Observe(new ResponseObservation(Sha256Hex.Of("model").Value, Sha256Hex.Of("model").Value, response));
            lease.Finish(InferenceLeaseState.ResponseAccepted, now);
            await using (var context = await factory.CreateDbContextAsync(Token))
            {
                context.InferenceLeases.Add(lease);
                await context.SaveChangesAsync(Token);
            }

            if (firstLease.Length == 0)
            {
                firstLease = lease.Id;
            }

            var additions = separateAssignments
                ? ordinal == 0 ? Array.Empty<EngineeringFileChange>() : (extraFiles ?? []).ToArray()
                : (extraFiles ?? []).Skip(ordinal * 2).Take(2).ToArray();
            await store.UpdateAsync(project.Id, admitted.Run.Id, (state, _) =>
            {
                state.StartTask(item.Id, now);
                state.CompleteTask(item.Id, new EngineeringChangeSet("Save exact fixture source.",
                    separateAssignments && ordinal > 0 ? additions :
                        [new EngineeringFileChange("index.html", "Browser entry", html), .. additions], []), now, proven ? response : null);
                return (true, (AtlasLedgerEntry?)null);
            }, Token);
        }

        await store.UpdateAsync(project.Id, admitted.Run.Id, (state, _) =>
        {
            state.Finish(true, null, now);
            return (true, (AtlasLedgerEntry?)null);
        }, Token);
        return (project.Id, admitted.Run.Id, firstLease);
    }

    private protected Task<VerificationSource> ReadSourceAsync(ProjectId project, string run) =>
        host.Services.GetRequiredService<IEngineeringVerificationReader>().ReadAsync(project, run, Token);

    // Used by ActualBehavioralQualificationTests

    // These criteria describe actual assertions in the reviewed evaluator, not generic calculator functionality.
    private protected static readonly ImplementationOutline QualifiedCalculatorOutline = new("Evaluate the specified Calculation Journal behaviors.",
        [
            new ImplementationWorkItem("arithmetic", "Arithmetic", "Support the specified calculator interactions.", [],
                ["Starting at 0, mouse buttons 2, Add, 3 and Equals display 5.",
                 "Starting at 0, keyboard input 12.5/2 followed by Enter displays 6.25.",
                 "Keyboard input 0.1+0.2 followed by Enter displays 0.3.",
                 "Typing 19 then Backspace displays 1; typing 2 displays 12. After Clear, 9/0 displays Cannot divide by zero; Clear displays 0 and 6/2 displays 3."]),
            new ImplementationWorkItem("history", "Calculation history", "Support the specified history interactions.", ["arithmetic"],
                ["After 8+2, Clear and Back recall display 10; after Clear and 7*3, History contains two entries and recalling 8 + 2 = 10 displays 10.",
                 "After 2+3 displays 5, reload the page; History contains one entry and recalling 2 + 3 = 5 displays 5.",
                 "After 2+3 displays 5, restart the browser with the same private profile; History contains one entry and recalling 2 + 3 = 5 displays 5."]),
        ],
        ["Use the independent fixed Calculation Journal evaluator."], []);

    private protected static readonly ImplementationOutline UncoveredCalculatorOutline = new("Evaluate a deliberately uncovered calculator export requirement.",
        [new ImplementationWorkItem("export", "CSV export", "Download the calculation history as a CSV file.", [],
            ["Export downloads a CSV file containing the exact history with correctly escaped fields."])],
        ["Require an independent CSV download and content check."], []);

    private protected sealed class ActualQaFactory(ILoggerFactory logs, string qaModel) : IChatClientFactory
    {
        public IChatClient Create(string model, CodingAssistant.Application.Agents.AgentPurpose purpose)
        {
            if (model != qaModel || purpose != CodingAssistant.Application.Agents.AgentPurpose.BehavioralContractReview)
            {
                throw new InvalidOperationException("Unexpected actual inference role or model.");
            }

            return new OllamaChatClient(model, purpose, logs.CreateLogger<OllamaChatClient>());
        }
    }

    // Used by BehavioralAdvisoryTests

    private protected static string AdvisoryReply(string verdict) => JsonSerializer.Serialize(new
    {
        verdict,
        rationale = "Independent assessment of the exact approved requirement and the mapped trusted evaluator.",
    });

    /// <summary>The fixture steps on a host other than the class's own.</summary>
    private sealed class OnHost(TestHost local) : VerificationScopeFixture(local);

    private protected static async Task<(ProjectId Project, string Run, BehavioralMappingApprovalView Mapping)> ApprovedAdvisoryFixtureAsync(
        TestHost local)
    {
        var fixture = new OnHost(local);
        var (project, run, _, request) = await fixture.CoverageFixtureAsync();
        var mappings = local.Services.GetRequiredService<IBehavioralMappingStore>();
        var proposal = await mappings.PrepareAsync(project, request, Token);
        var approved = await mappings.ApproveAsync(project, new(request, proposal.Confirmation), Token);
        return (project, run, approved);
    }

    // Used by BehavioralCoveragePreviewTests

    // Independently authored expected sequences, not copied from the actual projection at runtime.
    private protected static readonly BehavioralAssertionOperation[][] ExpectedAssertionOperations =
    [
        [Op("RequireDisplayEquals", "0"), Op("ClickExactButton", "2"), Op("ClickExactButton", "Add"),
            Op("ClickExactButton", "3"), Op("ClickExactButton", "Equals"), Op("RequireDisplayEquals", "5")],
        [Op("RequireDisplayEquals", "0"), Op("KeyboardType", "12.5/2"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "6.25")],
        [Op("RequireDisplayEquals", "0"), Op("KeyboardType", "0.1+0.2"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "0.3")],
        [Op("KeyboardType", "19"), Op("KeyboardPress", "Backspace"), Op("RequireDisplayEquals", "1"),
            Op("KeyboardType", "2"), Op("RequireDisplayEquals", "12"), Op("ClickExactButton", "Clear"),
            Op("KeyboardType", "9/0"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "Cannot divide by zero"),
            Op("ClickExactButton", "Clear"), Op("RequireDisplayEquals", "0"),
            Op("KeyboardType", "6/2"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "3")],
        [Op("KeyboardType", "8+2"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "10"),
            Op("ClickExactButton", "Clear"), Op("ClickExactButton", "Back recall"), Op("RequireDisplayEquals", "10"),
            Op("ClickExactButton", "Clear"), Op("KeyboardType", "7*3"), Op("KeyboardPress", "Enter"),
            Op("RequireDisplayEquals", "21"), Op("ClickExactButton", "History"), Op("RequireHistoryItemCountEquals", "2"),
            Op("ClickExactHistoryButton", "8 + 2 = 10"), Op("RequireDisplayEquals", "10")],
        [Op("KeyboardType", "2+3"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "5"), Op("ReloadPage", ""),
            Op("ClickExactButton", "History"), Op("RequireHistoryItemCountEquals", "1"),
            Op("ClickExactHistoryButton", "2 + 3 = 5"), Op("RequireDisplayEquals", "5")],
        [Op("KeyboardType", "2+3"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "5"),
            Op("RequireRestartFunction", "function", "s"), Op("InvokeTrustedRestart", "reopened", "s"),
            Op("ClickExactButton", "History", "reopened"), Op("RequireHistoryItemCountEquals", "1", "reopened"),
            Op("ClickExactHistoryButton", "2 + 3 = 5", "reopened"), Op("RequireDisplayEquals", "5", "reopened")],
    ];

    private protected static BehavioralAssertionOperation Op(string kind, string value, string target = "p") => new(kind, target, value);

    private protected async Task<(ProjectId Project, string Run, BehavioralContractInput Input, BehavioralCoveragePreviewRequest Request)> CoverageFixtureAsync()
    {
        var (project, run, _) = await SeedAsync(outline: QualifiedCalculatorOutline);
        var source = await ReadSourceAsync(project, run);
        var mappings = EvaluationCases.Select((name, index) =>
            new BehavioralMapping(index < 4 ? $"arithmetic:{index + 1}" : $"history:{index - 3}", [name])).ToArray();
        var review = new BehavioralReviewRequest(run, source.State.SourceFingerprint(), source.LineageSha256, mappings);
        var input = host.Services.GetRequiredService<IBehavioralContractInspector>().Capture(source, review);
        var obligations = mappings.Select((m, i) =>
            new BehavioralCriterionObligations(m.CriterionId, [new(m.Cases[0], ExpectedAssertionOperations[i])])).ToArray();
        return (project, run, input, new(review, obligations));
    }

    // Used by BehavioralMappingApprovalTests

    private protected sealed class MappingDriverFixture : IBehavioralDriverEvidenceSource
    {
        internal bool Available { get; set; } = true;
        internal string Evidence { get; set; } = Sha256Hex.Of("fixture driver evidence").Value;
        internal bool RestartQualified { get; set; } = true;

        internal Func<CancellationToken, Task>? BeforeReturn { get; set; }

        public async Task<BehavioralDriverSnapshot> CaptureAsync(AppDbContext context, string evaluatorSha256, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!Available)
            {
                throw new DomainException(ErrorCode.EvaluationBinderProvenanceRequired);
            }

            var binding = new BehavioralDriverBinding("trusted-calculation-driver-binding-v1", evaluatorSha256, Evidence,
                RestartQualified ? ["FreshIsolatedSession", "NewBrowserProcessSamePrivateProfile"] : ["FreshIsolatedSession"]);
            if (BeforeReturn is { } pause)
            {
                await pause(cancellation);
            }

            return new BehavioralDriverSnapshot(binding, _ =>
            {
                if (!Available || Evidence != binding.EvidenceSha256)
                {
                    throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
                }
            }, () => { });
        }
    }

    // Used by CollaborationDecisionWorkflowTests

    private protected static string DecisionUrl(ProjectId project, CollaborationView session) => CollaborationUrl(project) + "/" + session.Id + "/decisions";

    private protected static async Task<CollaborationDecisionView> PostDecisionAsync(HttpClient client, string url, StartCollaborationDecisionRequest request)
    {
        using var response = await client.PostAsJsonAsync(url, request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"Decision admission failed ({(int)response.StatusCode}): {body}");
        return JsonSerializer.Deserialize<CollaborationDecisionView>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private protected async Task<Job> WaitDecisionAsync(CollaborationDecisionView decision) =>
        await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(decision.Id), Token)
            .WaitAsync(TestLimits.Stuck, Token);

    // Used by CollaborationWorkflowTests

    private protected static string CollaborationUrl(ProjectId project) => $"/api/projects/{project}/collaboration";

    private protected async Task<string> ApproveCollaborationPolicyAsync(HttpClient client, ProjectId project, string run, bool repair = false)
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

    private protected async Task<CollaborationPreview> PreviewCollaborationAsync(HttpClient client, ProjectId project, string run) =>
        (await client.GetFromJsonAsync<CollaborationPreview>(CollaborationUrl(project) + "/preview?runId=" + run, Token))!;

    private protected async Task<CollaborationView> StartCollaborationAsync(HttpClient client, ProjectId project, string run, bool repair = false)
    {
        await ApproveCollaborationPolicyAsync(client, project, run, repair);
        var preview = await PreviewCollaborationAsync(client, project, run);
        var request = new StartCollaborationRequest(HexId.New(), run, preview.BindingSha256, "START " + preview.BindingSha256);
        using var response = await client.PostAsJsonAsync(CollaborationUrl(project), request, Token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CollaborationView>(Token))!;
    }

    // Used by DelegatedTriageWorkflowTests

    private protected static string TriageUrl(ProjectId project, CollaborationView session) =>
        CollaborationUrl(project) + "/" + session.Id + "/triage";

    private protected static async Task<DelegatedTriageView> PostTriageAsync(HttpClient client, string url, StartDelegatedTriageRequest request)
    {
        using var response = await client.PostAsJsonAsync(url, request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"Triage admission failed ({(int)response.StatusCode}): {body}");
        return JsonSerializer.Deserialize<DelegatedTriageView>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    // Used by EvaluationReviewBindingTests

    private protected static readonly string[] EvaluationCases =
    [
        "mouse_2_plus_3_equals_5", "keyboard_12_5_divided_by_2", "decimal_0_1_plus_0_2",
        "backspace_and_divide_by_zero", "back_and_history_recall", "history_survives_page_reload",
        "history_survives_browser_restart",
    ];

    // Used by LeadReviewWorkflowTests

    private protected static string LeadUrl(ProjectId project) => $"/api/projects/{project}/lead-reviews";

    private protected async Task<StartLeadReviewRequest> LeadRequestAsync(ProjectId project, string run)
    {
        var source = await ReadSourceAsync(project, run);
        return new StartLeadReviewRequest(run, source.State.SourceFingerprint());
    }

    private protected async Task<LeadReviewView> RunLeadAsync(ProjectId project, string run, HttpClient client)
    {
        var response = await client.PostAsJsonAsync(LeadUrl(project), await LeadRequestAsync(project, run), Token);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var admitted = (await response.Content.ReadFromJsonAsync<LeadReviewView>(cancellationToken: Token))!;
        var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(admitted.Id), Token).WaitAsync(TestLimits.Stuck, Token);
        Assert.Equal(JobState.Succeeded, finished.State);
        return (await client.GetFromJsonAsync<LeadReviewView>(LeadUrl(project) + "/" + admitted.Id, Token))!;
    }

    // Used by LineageAutonomousConvergenceTests

    private protected static async Task<LineageRepairView> AwaitLineageStateAsync(ILineageRepairStore store, ProjectId project,
        string id, Func<LineageRepairView, bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TestLimits.Stuck);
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

    // Used by LineageRepairWorkflowTests

    private protected static string LineageUrl(ProjectId project, CollaborationView session) =>
        CollaborationUrl(project) + "/" + session.Id + "/lineage-repair";

    private protected async Task<(CollaborationView Session, LineageRepairView Authority, DelegatedRepairRequest Request)>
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

    private protected static async Task<RepairCycleView> AdmitLineageAsync(HttpClient client, string url, DelegatedRepairRequest request)
    {
        using var response = await client.PostAsJsonAsync(url + "/admit", request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"Lineage admission failed ({(int)response.StatusCode}): {body}");
        return JsonSerializer.Deserialize<RepairCycleView>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    // Used by RepairCycleWorkflowTests

    private protected async Task<RepairProposalView> ClassifiedProposalAsync(ProjectId project, string run, HttpClient client)
    {
        var lead = await LeadWithFindingAsync(project, run, client);
        var proposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, lead.Id));
        var classified = await client.PostAsJsonAsync(ProposalUrl(project) + "/" + proposal.Id + "/triage",
            ClassifyRequest(proposal), Token);
        classified.EnsureSuccessStatusCode();
        return (await classified.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;
    }

    // Used by RepairProposalWorkflowTests

    private protected const string RepairLeadFinding = """
        {"disposition":"ChangesRequested","summary":"Static concern about the notes entry page.",
         "findings":[{"severity":"Major","category":"Correctness","path":"index.html","line":1,
          "evidence":"<h1>Notes</h1>","impact":"The page may not list saved notes.",
          "resolution":"Inspect the listing logic.","verification":"Check rendering of a saved note."}]}
        """;

    /// <summary>Three rejected answers leave three events with file, attempt and category, and nothing else.</summary>
    private protected async Task AssertRejectionsAsync(ProjectId project, string review, string kind, string category)
    {
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var events = await context.ActivityEvents.Where(e => e.ProjectId == project && e.Kind == kind)
            .OrderBy(e => e.Sequence).ToListAsync(Token);
        Assert.All(events, e => Assert.Equal(review, e.ReferenceId));
        Assert.Equal(Enumerable.Range(1, 3).Select(attempt =>
            $$"""{"path":"index.html","attempt":{{attempt}},"category":"{{category}}"}"""), events.Select(e => e.PayloadJson));
    }

    private protected static string ProposalUrl(ProjectId project) => $"/api/projects/{project}/repair-proposals";

    private protected async Task<LeadReviewView> LeadWithFindingAsync(ProjectId project, string run, HttpClient client,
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

    private protected async Task<RepairProposalView> ProposeRepairAsync(ProjectId project, HttpClient client,
        CreateRepairProposalRequest request)
    {
        using var response = await client.PostAsJsonAsync(ProposalUrl(project), request, Token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RepairProposalView>(cancellationToken: Token))!;
    }

    private protected static ClassifyRepairFindingRequest ClassifyRequest(RepairProposalView proposal, string classification = "ImplementationDefect") =>
        new(proposal.ProposalSha256, proposal.Revision, "index.html", 0, classification, "Inspect the exact cited source construct.");
}
