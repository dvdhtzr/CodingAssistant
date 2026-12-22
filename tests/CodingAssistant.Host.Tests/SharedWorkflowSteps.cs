using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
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
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

// Helpers that several feature test classes share. Not compiled into the campaign project.
public abstract partial class VerificationScopeFixture
{
    // From BehavioralAdvisoryTests

    private protected static async Task<Job> WaitAdvisoryAsync(TestHost local, string id) =>
        await local.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(id), Token)
            .WaitAsync(TimeSpan.FromSeconds(30), Token);

    // From BehavioralAssertionProjection

    private protected static string StructuredSemanticEvidence(BehavioralCriterion criterion, string evaluatorSource)
    {
        var cases = criterion.Cases.Select(name => ProjectAssertions(name, evaluatorSource)).ToArray();
        return "APPROVED CRITERION AND MAPPING (JSON data):\n" + JsonSerializer.Serialize(criterion) +
            "\n\nSTATIC ASSERTION PROJECTION (ordered actions and required comparisons; not execution results):\n" +
            "p is the current page. reopened is the page returned by the trusted restart function. " +
            "RequireDisplayEquals reads output#display trimmed text. RequireHistoryItemCountEquals counts li elements in the Calculation history region. " +
            "ClickExactButton uses an exact accessible button name; ClickExactHistoryButton uses the exact accessible button name inside the history region. " +
            "The trusted driver contract requires restart to create a new browser process with the same private profile; this is a driver precondition, not an observed result.\n" +
            JsonSerializer.Serialize(cases, new JsonSerializerOptions { WriteIndented = true }) +
            "\n\nSOURCE CROSS-REFERENCE:\n" + FocusedSemanticEvidence(criterion, evaluatorSource);
    }

    // A deterministic comparison for explicitly typed, ordered steps. It does not interpret prose.
    private protected static bool ContainsExactSequence(AssertionCase actual, params (string Kind, string Target, string Value)[] required)
    {
        if (required.Length == 0 || required.Length > actual.Steps.Count)
        {
            return false;
        }

        return Enumerable.Range(0, actual.Steps.Count - required.Length + 1).Any(start =>
            required.Select((step, offset) => (step, actual: actual.Steps[start + offset]))
                .All(pair => pair.step == (pair.actual.Kind, pair.actual.Target, pair.actual.Value)));
    }

    private protected static AssertionCase ProjectAssertions(string name, string evaluatorSource)
    {
        if (Sha256Hex.Of(evaluatorSource).Value != DiagnosticEvaluatorSha256)
        {
            throw new InvalidOperationException("Unrecognized evaluator identity.");
        }

        var lines = evaluatorSource.Split('\n');
        var prefix = $"  checks.{name}=await runCase('{name}',";
        var start = Assert.Single(Enumerable.Range(0, lines.Length), i => lines[i].StartsWith(prefix, StringComparison.Ordinal));
        var end = Array.FindIndex(lines, start + 1, line => line == "  });");
        Assert.True(end > start);
        var steps = new List<AssertionStep>();
        for (var i = start + 1; i < end; i++)
        {
            foreach (var part in lines[i].Trim().Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var line = i + 1;
                void Add(string kind, string target, string value) => steps.Add(new(kind, target, value, line));
                Match MatchPart(string pattern) => Regex.Match(part, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                var match = MatchPart(@"^await type\((p|reopened),'([^']+)'\)$");
                if (match.Success)
                {
                    Add("KeyboardType", match.Groups[1].Value, match.Groups[2].Value);
                    Add("KeyboardPress", match.Groups[1].Value, "Enter");
                    continue;
                }

                match = MatchPart(@"^await (p|reopened)\.keyboard\.(type|press)\('([^']+)'\)$");
                if (match.Success)
                {
                    Add(match.Groups[2].Value == "type" ? "KeyboardType" : "KeyboardPress", match.Groups[1].Value, match.Groups[3].Value);
                    continue;
                }

                match = MatchPart(@"^await (click|recall)\((p|reopened),'([^']+)'\)$");
                if (match.Success)
                {
                    Add(match.Groups[1].Value == "click" ? "ClickExactButton" : "ClickExactHistoryButton",
                        match.Groups[2].Value, match.Groups[3].Value);
                    continue;
                }

                if (part == "for(const key of ['2','Add','3','Equals'])await click(p,key)")
                {
                    foreach (var key in new[] { "2", "Add", "3", "Equals" })
                    {
                        Add("ClickExactButton", "p", key);
                    }

                    continue;
                }

                match = MatchPart(@"^(if\(await result\((p|reopened)\)!=='([^']+)'\)return false|return await result\((p|reopened)\)==='([^']+)')$");
                if (match.Success)
                {
                    var guard = match.Groups[2].Success;
                    Add("RequireDisplayEquals", match.Groups[guard ? 2 : 4].Value, match.Groups[guard ? 3 : 5].Value);
                    continue;
                }

                match = MatchPart(@"^if\(await count\((p|reopened)\)!==([0-9]+)\)return false$");
                if (match.Success)
                {
                    Add("RequireHistoryItemCountEquals", match.Groups[1].Value, match.Groups[2].Value);
                    continue;
                }

                if (part == "if(await result(p)!=='5'||typeof s.restart!=='function')return false")
                {
                    Add("RequireDisplayEquals", "p", "5");
                    Add("RequireRestartFunction", "s", "function");
                    continue;
                }

                if (part == "await p.reload()")
                {
                    Add("ReloadPage", "p", "");
                    continue;
                }

                if (part == "const reopened=await s.restart()")
                {
                    Add("InvokeTrustedRestart", "s", "reopened");
                    continue;
                }

                throw new InvalidOperationException($"Unsupported pinned evaluator statement at line {line}.");
            }
        }

        return new(name, steps);
    }

    private protected sealed record AssertionCase(string Name, IReadOnlyList<AssertionStep> Steps);

    // Prototype only: no production admission, no JavaScript execution, no inferred verdicts.
    // The known evaluator hash pins the helper semantics and accepted statement grammar.
    private protected sealed record AssertionStep(string Kind, string Target, string Value, int SourceLine);

    // From BehavioralSemanticEvidenceExperiment

    private protected static string FocusedSemanticEvidence(BehavioralCriterion criterion, string evaluatorSource)
    {
        if (Sha256Hex.Of(evaluatorSource).Value != DiagnosticEvaluatorSha256)
        {
            throw new InvalidOperationException("Diagnostic evaluator changed; review the experiment before proceeding.");
        }

        var lines = evaluatorSource.Split('\n');
        var firstCase = Array.FindIndex(lines, line => line.StartsWith("  checks.", StringComparison.Ordinal));
        if (firstCase < 1 || criterion.Cases.Count == 0)
        {
            throw new InvalidOperationException("Missing diagnostic case evidence.");
        }

        var excerpts = new List<string>();
        foreach (var name in criterion.Cases)
        {
            var prefix = $"  checks.{name}=await runCase('{name}',";
            var start = Assert.Single(Enumerable.Range(0, lines.Length), i => lines[i].StartsWith(prefix, StringComparison.Ordinal));
            var end = Array.FindIndex(lines, start + 1, line => line == "  });");
            Assert.True(end > start);
            Assert.DoesNotContain(lines[(start + 1)..end], line => line.StartsWith("  checks.", StringComparison.Ordinal));
            excerpts.Add($"CASE {name}, original lines {start + 1}-{end + 1}:\n" + string.Join("\n", lines[start..(end + 1)]));
        }

        return "APPROVED CRITERION AND MAPPING (JSON data):\n" + JsonSerializer.Serialize(criterion) +
            "\n\nTRUSTED EVALUATOR PREAMBLE AND SHARED HELPERS (verbatim):\n" +
            string.Join("\n", lines[..firstCase]) +
            "\n\nMAPPED CASES (verbatim source excerpts, unrelated case bodies omitted):\n" +
            string.Join("\n\n", excerpts);
    }

    // Diagnostic candidate only. No production review binding or approved contract is created.
    // The exact known evaluator is required; this is not a general JavaScript parser.
    private protected const string DiagnosticEvaluatorSha256 = "5018a58d73561739f844da056f99b6d3fa197b8d106373be3db9c97f7f99c09a";

    // From CollaborationDecisionWorkflowTests

    private protected static async Task<CollaborationDecisionView> ReadDecisionAsync(HttpClient client, string url)
    {
        var body = await client.GetFromJsonAsync<JsonElement>(url, Token);
        var item = Assert.Single(body.GetProperty("decisions").EnumerateArray());
        return item.Deserialize<CollaborationDecisionView>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private protected async Task<StartCollaborationDecisionRequest> DecisionRequestAsync(ProjectId project, CollaborationView session)
    {
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync(Token);
        var assignment = await db.EngineeringMessages.Where(m => m.ProjectId == project && m.RunId == session.Binding.RunId &&
            m.Kind == EngineeringMessageKind.TaskAssignment).OrderBy(m => m.Sequence).FirstAsync(Token);
        return new(HexId.New(), session.Revision, session.BindingSha256, assignment.Sequence);
    }

    // From CollaborationWorkflowTests

    private protected static ChangeCollaborationRequest SessionChange(CollaborationView session, string action) =>
        new(session.Revision, session.BindingSha256, action + " " + session.BindingSha256);

    // From DelegatedRepairWorkflowTests

    private protected async Task<(CollaborationView Session, DelegatedRepairGrantView Grant, DelegatedRepairRequest Request)>
        PrepareDelegatedRepairAsync(ProjectId project, string run, HttpClient client, bool delegatedTriage = false)
    {
        var session = await StartCollaborationAsync(client, project, run, repair: true);
        var grant = await ApproveGrantAsync(project, session, client);
        RepairProposalView classified;
        if (delegatedTriage)
        {
            var review = await LeadWithFindingAsync(project, run, client);
            var proposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, review.Id));
            var triage = await PostTriageAsync(client, TriageUrl(project, session),
                new StartDelegatedTriageRequest(HexId.New(), session.Revision, session.BindingSha256, proposal.Id,
                    proposal.ProposalSha256, proposal.TriageSha256, proposal.Revision, "index.html", 0));
            Assert.Equal(JobState.Succeeded, (await WaitTriageAsync(triage)).State);
            classified = (await client.GetFromJsonAsync<RepairProposalView>(ProposalUrl(project) + "/" + proposal.Id + "/triage", Token))!;
            Assert.NotNull(Assert.Single(classified.Decisions).Delegated);
        }
        else
        {
            classified = await ClassifiedProposalAsync(project, run, client);
        }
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
            Assert.Equal("DecisionCommitted", (await ReadDecisionAsync(client, DecisionUrl(project, session))).Outcome);
            var request = new DelegatedRepairRequest(grant.Binding.GrantId, grant.BindingSha256, decision.Id,
                classified.Id, classified.ProposalSha256, classified.TriageSha256, classified.Revision, ["index.html"]);
            return (session, grant, request);
        }
        finally
        {
            host.Chat.DecisionReply = original;
        }
    }

    private protected async Task<DelegatedRepairGrantView> ApproveGrantAsync(ProjectId project, CollaborationView session, HttpClient client)
    {
        var url = GrantUrl(project, session);
        var id = HexId.New();
        var previewRequest = new PreviewRepairGrantRequest(id, ["index.html"]);
        using var previewResponse = await client.PostAsJsonAsync(url + "/preview", previewRequest, Token);
        previewResponse.EnsureSuccessStatusCode();
        var preview = (await previewResponse.Content.ReadFromJsonAsync<DelegatedRepairGrantPreview>(Token))!;
        Assert.Equal(preview.Binding.Digest(), preview.BindingSha256);
        var approval = new ApproveRepairGrantRequest(id, ["index.html"], preview.BindingSha256,
            "AUTHORIZE REPAIR " + preview.BindingSha256);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, approval with
        {
            Confirmation = "START " + preview.BindingSha256,
        }, Token)).StatusCode);
        using var approved = await client.PostAsJsonAsync(url, approval, Token);
        approved.EnsureSuccessStatusCode();
        var grant = (await approved.Content.ReadFromJsonAsync<DelegatedRepairGrantView>(Token))!;
        Assert.True(grant.CanAdmit);
        using var replay = await client.PostAsJsonAsync(url, approval, Token);
        replay.EnsureSuccessStatusCode();
        Assert.Equal(grant.BindingSha256, (await replay.Content.ReadFromJsonAsync<DelegatedRepairGrantView>(Token))!.BindingSha256);
        return grant;
    }

    private protected static string GrantUrl(ProjectId project, CollaborationView session) =>
        CollaborationUrl(project) + "/" + session.Id + "/repair-grants";

    // From DelegatedTriageWorkflowTests

    private protected async Task<Job> WaitTriageAsync(DelegatedTriageView view) =>
        await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(view.Id), Token)
            .WaitAsync(TimeSpan.FromSeconds(20), Token);

    // From DeliveryEvidenceTests

    private protected static string DeliveryUrl(ProjectId project) => $"/api/projects/{project}/delivery-evidence";

    // From EvaluationReviewBindingTests

    private protected static BehavioralReviewEvidence Reviewed(EvaluationPlanningInput input, JsonObject contract) =>
        new(new string('a', 32), input.Scope.TaskId, "Reviewed", EvaluatorHash,
            EvaluationReviewBinding.ContractIdentity(input, EvaluatorHash, JsonSerializer.SerializeToElement(contract)),
            JsonSerializer.SerializeToElement(contract));

    // Synthetic structural fixtures only: notes criteria are deliberately NOT a semantically reviewed
    // calculator contract. No fixture receipt or provider is registered in production.
    private protected static JsonObject Contract(EvaluationPlanningInput input) =>
        JsonSerializer.SerializeToNode(new
        {
            contractId = "calculation-journal-v1",
            planSha256 = input.Scope.PlanSha256,
            specificationSha256 = input.Scope.SpecificationSha256,
            architectureSha256 = input.Scope.ArchitectureSha256,
            mappings = input.Criteria.Select(c => new
            {
                criterionId = c.Id,
                criterionText = c.Text,
                cases = EvaluationCases.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
            }),
        })!.AsObject();

    private protected static JsonObject Preview(EvaluationPlanningInput input, JsonObject contract, string? evaluator = null)
    {
        evaluator ??= EvaluatorHash;
        var scope = input.Scope;
        var candidate = new
        {
            schemaVersion = 1,
            taskId = scope.TaskId,
            engineeringRunId = scope.EngineeringRunId,
            planRevision = scope.PlanRevision,
            planSha256 = scope.PlanSha256,
            specificationVersion = scope.SpecificationVersion,
            specificationSha256 = scope.SpecificationSha256,
            architectureSha256 = scope.ArchitectureSha256,
            model = scope.Model,
            sourceFingerprint = scope.SourceFingerprint,
            scopeSha256 = scope.ScopeSha256,
            archiveSha256 = input.Archive.ArchiveSha256,
            evaluatorVersion = "calculation-journal-v1",
            evaluatorSha256 = evaluator,
            checks = EvaluationCases,
            files = scope.Files.Select(f => new { path = f.Path, sha256 = f.Sha256, utf8Bytes = f.Utf8Bytes }),
        };
        var descriptor = JsonSerializer.SerializeToNode(new
        {
            schemaVersion = 1,
            candidateSha256 = EvaluationHash(JsonSerializer.Serialize(candidate)),
            taskId = scope.TaskId,
            runId = scope.EngineeringRunId,
            planSha256 = scope.PlanSha256,
            specificationSha256 = scope.SpecificationSha256,
            architectureSha256 = scope.ArchitectureSha256,
            sourceFingerprint = scope.SourceFingerprint,
            scopeSha256 = scope.ScopeSha256,
            archiveSha256 = input.Archive.ArchiveSha256,
            model = scope.Model,
            contractId = "calculation-journal-v1",
            evaluatorSha256 = evaluator,
            qualification = new
            {
                receiptSha256 = EvaluationHash("synthetic receipt"),
                recordedAtUtc = "2026-12-02T12:00:00Z",
                imageId = "sha256:" + EvaluationHash("image"),
                registryDigest = "mcr.microsoft.com/playwright@sha256:" + EvaluationHash("registry"),
                seccompSha256 = EvaluationHash("seccomp"),
                fixturePidLimit = 256,
                evaluatorSha256 = evaluator,
                driverSha256 = EvaluationHash("driver"),
                guestSha256 = EvaluationHash("guest"),
                hostProvenanceEstablished = false,
                runtimeQualified = false,
                executionEnabled = false,
            },
            mappings = contract["mappings"]!.DeepClone(),
        })!.AsObject();
        descriptor["admissionSha256"] = EvaluationHash(descriptor.ToJsonString());
        descriptor["status"] = "ADMISSION_PREVIEW_ONLY";
        descriptor["executionEnabled"] = false;
        descriptor["runtimeQualified"] = false;
        descriptor["generatedArtifactVerified"] = false;
        descriptor["blockers"] = JsonSerializer.SerializeToNode(new[]
        {
            "HOST_PROVENANCE_NOT_ESTABLISHED", "EXECUTION_ADAPTER_NOT_QUALIFIED",
            "DURABLE_OWNER_EXECUTION_AUTHORIZATION_REQUIRED",
        });
        return descriptor;
    }

    private protected async Task<EvaluationPlanningInput> EvaluationInputAsync()
    {
        var (project, run, _) = await SeedAsync();
        var source = await ReadSourceAsync(project, run);
        return EvaluationPlanningInput.Capture(source, StaticWebVerificationScope.Preview(source).ReviewBindingSha256!);
    }

    private protected static string EvaluationHash(string text) => Sha256Hex.Of(text).Value;

    private protected static EvaluationReviewBinding Bind(EvaluationPlanningInput input, BehavioralReviewEvidence? review,
        JsonObject preview) => EvaluationReviewBinding.Prepare(input, review, JsonSerializer.SerializeToElement(preview));

    private protected static string EvaluatorHash => EvaluationHash("synthetic evaluator");

    // From HostChosenStepTests

    /// <summary>The saved message, decision view and activity all name the host, and none of them name a model lease.</summary>
    private protected async Task AssertHostChoiceAsync(HttpClient client, ProjectId project, string url, string reason, string kind, string? requestedRole)
    {
        var view = await ReadDecisionAsync(client, url);
        Assert.Equal("DecisionCommitted", view.Outcome);
        Assert.Equal(reason, view.HostReason);
        Assert.False(view.RepairAuthorized);
        var message = Assert.Single(await host.Services.GetRequiredService<IAgentCommunicationStore>()
            .ListAsync(project, 0, AgentRole.TechnicalLead, "outbox", Token));
        Assert.Equal(reason, message.Proposal.HostReason);
        Assert.Equal(kind, message.Proposal.Draft.Kind);
        Assert.Equal(requestedRole, message.Proposal.Draft.RequestedRole);
        Assert.Null(message.LeaseId);
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var activity = Assert.Single(await db.ActivityEvents.Where(e => e.ProjectId == project && e.ReferenceType == "AgentCommunication").ToListAsync(Token));
        Assert.Equal("TechnicalLeadStepChosenByHost", activity.Kind);
        Assert.Equal(ActivityActor.Host, activity.Actor);
        Assert.Equal(ActivityOrigin.HostObservation, activity.Origin);
        Assert.Null(activity.Model);
        Assert.Contains(reason, activity.PayloadJson, StringComparison.Ordinal);
    }

    // From IssueDispositionEndpointTests

    private protected static object DispositionBody(bool ownerAuthorized = true, int expectedRevision = 0,
        string rationale = "Reviewed: the layering is acceptable for this slice.") =>
        new { rationale, expectedRevision, ownerAuthorized };

    private protected async Task<EngineeringIssuePage> IssuesPageAsync(ProjectId project, string run, HttpClient client) =>
        (await client.GetFromJsonAsync<EngineeringIssuePage>(IssueUrl(project, run), Token))!;

    private protected static string DispositionUrl(ProjectId project, string issueId) =>
        $"/api/projects/{project}/engineering-issues/{issueId}/disposition";

    // From LineageChildInvestigationTests

    private protected const string ResidualLineageRecheck = """
        {"verdict":"NotAddressed","rationale":"Independent static evidence still indicates a listing concern."}
        """;

    private protected static async Task<LineageRepairView> AwaitChildInvestigationAsync(ILineageRepairStore store, ProjectId project,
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

    // From LineageOperationalConvergenceTests

    private protected static string OperationalRepairReply(string body) =>
        LineageRepairReply.Replace("<h1>Saved notes</h1><p>Repaired listing</p>", body, StringComparison.Ordinal);

    // From LineageRepairWorkflowTests

    private protected const string LineageRepairReply = """
        {"summary":"Corrects the notes listing entry point.","files":[{"path":"index.html","purpose":"Browser entry point","content":"<!doctype html><html><body><h1>Saved notes</h1><p>Repaired listing</p></body></html>"}],"verificationNotes":["Inspect listing of saved notes."]}
        """;

    // From NativeEvaluationPersistenceTests

    internal sealed class LedgerEvidence(NativeEvaluationEvidence evidence) : INativeEvaluationEvidenceReader
    {
        public NativeEvaluationEvidence? Evidence { get; set; } = evidence;

        public Task<NativeEvaluationEvidence?> ReadAsync(AppDbContext context, ProjectId projectId, string runId,
            string behavioralReviewId, CancellationToken cancellation)
        {
            Assert.NotNull(context.Database.CurrentTransaction);
            return Task.FromResult(Evidence);
        }
    }

    internal async Task<(ProjectId Project, string Run, string Lease, NativeEvaluationIdentity Identity,
        LedgerEvidence Evidence, EfNativeEvaluationLedger Ledger)> NativeLedgerAsync()
    {
        var (project, run, lease) = await SeedAsync();
        var source = await ReadSourceAsync(project, run);
        var input = EvaluationPlanningInput.Capture(source, StaticWebVerificationScope.Preview(source).ReviewBindingSha256!);
        var contract = Contract(input);
        var receipt = Reviewed(input, contract);
        var preview = Preview(input, contract);
        var identity = Bind(input, receipt, preview).Identity;
        var evidence = new LedgerEvidence(new NativeEvaluationEvidence(receipt.Id, receipt.ProjectId, receipt.State,
            receipt.EvaluatorSha256, receipt.ContractSha256, receipt.Contract, JsonSerializer.SerializeToElement(preview)));
        var ledger = new EfNativeEvaluationLedger(host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            evidence, new NativeEvaluationInspector(), TimeProvider.System);
        return (project, run, lease, identity, evidence, ledger);
    }

    // From QaReviewWorkflowTests

    private protected async Task<QaReviewView> RunQaAsync(ProjectId project, string run, HttpClient client)
    {
        var response = await client.PostAsJsonAsync(QaUrl(project), await LeadRequestAsync(project, run), Token);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var admitted = (await response.Content.ReadFromJsonAsync<QaReviewView>(cancellationToken: Token))!;
        var job = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(admitted.Id), Token)
            .WaitAsync(TimeSpan.FromSeconds(20), Token);
        Assert.Equal(JobState.Succeeded, job.State);
        return (await client.GetFromJsonAsync<QaReviewView>(QaUrl(project) + "/" + admitted.Id, Token))!;
    }

    private protected static string QaUrl(ProjectId project) => $"/api/projects/{project}/qa-reviews";

    // From RepairCycleWorkflowTests

    private protected const string ScopedRepairReply = """
        {"summary":"Repairs the notes listing entry point.","files":[{"path":"index.html","purpose":"Browser entry point",
         "content":"<!doctype html><html><body><h1>Notes</h1><p>Repaired listing</p></body></html>"}],
         "verificationNotes":["Open the page and confirm the listing."]}
        """;

    private protected static string RepairUrl(ProjectId project) => $"/api/projects/{project}/repair-cycles";

    private protected const string RepairedIndex = "<!doctype html><html><body><h1>Notes</h1><p>Repaired listing</p></body></html>";

    private protected static async Task WaitForCycleStoppedAsync(HttpClient client, ProjectId project, string cycleId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (true)
        {
            var cycle = await client.GetFromJsonAsync<JsonElement>(RepairUrl(project) + "/" + cycleId, Token);
            if (cycle.GetProperty("runStatus").GetString() != "Running")
            {
                return;
            }

            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException("The repair cycle did not stop after its reply was released.");
            }

            await Task.Delay(50, Token);
        }
    }

    private protected async Task<JsonElement> RecheckToCompletionAsync(ProjectId project, string cycleId, HttpClient client)
    {
        var started = await client.PostAsJsonAsync(RecheckUrl(project, cycleId), new { ownerAuthorized = true }, Token);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var recheckId = (await started.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("id").GetString()!;
        await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(recheckId), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
        return await client.GetFromJsonAsync<JsonElement>(RecheckUrl(project, cycleId) + "/" + recheckId, Token);
    }

    private protected const string ExcerptRemovedRepairReply = """
        {"summary":"Replaces the cited heading.","files":[{"path":"index.html","purpose":"Browser entry point",
         "content":"<!doctype html><html><body><h2>Saved notes</h2><p>Repaired listing</p></body></html>"}],
         "verificationNotes":["Open the page and confirm the listing."]}
        """;

    private protected async Task<JsonElement> AdmitRepairAsync(ProjectId project, HttpClient client, object request)
    {
        using var response = await client.PostAsJsonAsync(RepairUrl(project), request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Token));
    }

    // Proposed recheck contract (not yet implemented): the Lead or QA role rechecks the original findings against the
    // repaired child source. A model verdict never closes a finding; the deterministic evidence gate runs first.
    private protected const string RecheckAddressedReply = """
        {"verdicts":[{"reviewId":"{REVIEW}","findingIndex":0,"verdict":"Addressed","rationale":"The listing logic now renders saved notes."}]}
        """;

    private protected static object RepairRequest(RepairProposalView proposal, params string[] paths) =>
        new { proposalId = proposal.Id, proposalSha256 = proposal.ProposalSha256, paths, ownerAuthorized = true };

    private protected static string RecheckUrl(ProjectId project, string cycleId) => RepairUrl(project) + "/" + cycleId + "/recheck";

    // From RepairProposalWorkflowTests

    private protected async Task<QaReviewView> QaWithFindingAsync(ProjectId project, string run, HttpClient client)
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

    private protected static string IssueUrl(ProjectId project, string? run = null) =>
        $"/api/projects/{project}/engineering-issues" + (run is null ? "" : "?runId=" + run);

    private protected const string RepairQaFinding = """
        {"summary":"Static QA concern about the notes entry page.",
         "findings":[{"severity":"Major","requirement":"The page lists saved notes",
          "evidence":"The title is present but listing logic is uncertain.",
          "recommendation":"Inspect rendering of saved notes.","criterionId":"notes-page:1","sourceExcerpt":"<h1>Notes</h1>"}],
         "manualChecks":["Add a note and inspect the page."],"implementationEvidence":[],"crossFileObservations":[]}
        """;

    private protected const string RepairLeadArchitectureFinding = """
        {"disposition":"ChangesRequested","summary":"Static architecture concern about the notes entry page.",
         "findings":[{"severity":"Major","category":"Architecture","path":"index.html","line":1,
          "evidence":"<h1>Notes</h1>","impact":"Listing logic is mixed into the page markup.",
          "resolution":"Move listing logic out of the page.","verification":"Check the page renders saved notes."}]}
        """;

    // From RepairRecoveryWorkflowTests

    private protected static string RecoveryUrl(ProjectId project, string proposalId) =>
        $"/api/projects/{project}/repair-proposals/{proposalId}/recovery";

    private protected static void AssertStoppedRecovery(JsonElement history, string reason, string state)
    {
        Assert.False(history.GetProperty("cycleInFlight").GetBoolean());
        Assert.Equal(["NoProgress"], history.GetProperty("outcomes").EnumerateArray().Select(o => o.GetString()!));
        Assert.Equal(["index.html"], history.GetProperty("groundedFindingPaths").EnumerateArray().Select(p => p.GetString()!));
        Assert.Equal("Escalate", history.GetProperty("decision").GetProperty("action").GetString());
        Assert.Equal(reason, history.GetProperty("decision").GetProperty("reason").GetString());
        Assert.Equal(reason, history.GetProperty("stopped").GetProperty("reason").GetString());
        Assert.Equal(state, history.GetProperty("stopped").GetProperty("jobState").GetString());
    }

    // From VerificationScopeTests

    private protected static string Url(ProjectId project, string run) => $"/api/projects/{project}/engineering-runs/{run}/verification-scope";

    private protected static SourceSmokeAdmission Admission(JsonElement scope, string? requestId = null) =>
        new(requestId ?? HexId.New(), Field(scope, "scopeSha256"), Field(scope, "reviewBindingSha256"), true, FixturePins());

    private protected static SourceSmokeObservation Observation(SourceSmokeReceiptView item, SourceSmokePins pins) =>
        new(item.Id, item.ReviewBindingSha256, pins, true, 0, SmokeReport(pins));

    private protected static string SmokeReport(SourceSmokePins pins)
    {
        var checks = new Dictionary<string, bool>
        {
            ["exact_source_hashes"] = true,
            ["non_root"] = true,
            ["no_host_mounts"] = true,
            ["root_write_denied"] = true,
            ["network_denied"] = true,
            ["javascript_syntax"] = true,
            ["local_assets_linked"] = true,
            ["browser_rendered"] = true,
            ["source_integrity_unchanged"] = true,
        };
        return JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = "OWNER_INVOKED_DOCKER_SOURCE_SMOKE",
            recordedAtUtc = "2026-12-02T12:00:00Z",
            imageTag = "fixture",
            imageId = pins.ImageId,
            archiveSha256 = pins.ArchiveSha256,
            sourceSha256 = pins.RunnerSourceSha256,
            sourceFiles = pins.SourceFiles,
            status = "SMOKE_PASS_NOT_VERIFIED",
            generatedArtifactVerified = false,
            independentFunctionalVerification = false,
            browserSandbox = "DISABLED_CONTAINER_ONLY",
            passed = 9,
            required = 9,
            containerRemoved = true,
            reason = (string?)null,
            checks,
            modelInvoked = false,
            dockerNetwork = "none",
            hostMounts = 0,
            runtimeProfileQualified = false,
        });
    }

    private protected static SourceSmokePins FixturePins() => new("sha256:" + new string('a', 64),
        new string('b', 64), new string('c', 64), 1);
}
