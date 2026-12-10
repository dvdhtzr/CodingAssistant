using System.Text.Json;
using CodingAssistant.Agents;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D12AcceptedReadbackCommit = "873f31a0df3aa7b50bdbcbd92b18adb8b4651067";

    private sealed record D12SuccessorWorkItem(string IssueId, JsonElement Finding, JsonElement Decision);

    private static string D12SuccessorDirectory() => D12InvestigationDirectory() + "-successor";

    private static JsonElement D12SuccessorObject(string text, params string[] properties)
    {
        if (text.Length > 32768)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
        var value = document.RootElement.Clone();
        D12RequireObject(value, properties);
        return value;
    }

    private static void D12RequireObject(JsonElement value, params string[] properties)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        var actual = value.EnumerateObject().Select(item => item.Name).ToArray();
        if (actual.Length != properties.Length || !actual.ToHashSet(StringComparer.Ordinal).SetEquals(properties))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }
    }

    private static InvestigationFindingDisposition D12Disposition(JsonElement value)
    {
        var disposition = Field(value, "disposition");
        if (!Enum.TryParse<InvestigationFindingDisposition>(disposition, out var result) ||
            result.ToString() != disposition || !Enum.IsDefined(result))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        return result;
    }

    private static string[] D12Strings(JsonElement value, string name) =>
        value.GetProperty(name).EnumerateArray().Select(item => item.GetString() ??
            throw new DomainException(ErrorCode.ModelOutputRejected)).ToArray();

    private static InvestigationCitation[] D12Citations(JsonElement value) =>
        value.GetProperty("citations").EnumerateArray().Select(item =>
        {
            D12RequireObject(item, "path", "fileSha256", "line", "excerpt");
            return new InvestigationCitation(Field(item, "path"), Field(item, "fileSha256"),
                item.GetProperty("line").GetInt32(), Field(item, "excerpt"));
        }).ToArray();

    private const string D12ResponsePolicy =
        "Return one JSON object only, with exactly the requested properties. No markdown or tools. " +
        "Allowed dispositions: Unresolved, SourceSupportedForPlanning, Contradicted, Unrelated. " +
        "Citations are objects with path, fileSha256, line (one-based integer), excerpt (literal text). " +
        "Do not claim an actual display value, error or root cause observed at runtime beyond the failed-case booleans. " +
        "Never propose a source write or authorize a repair. A planning hypothesis is not functional verification.";

    private static AgentCall D12FindingCall(D12SuccessorBinding binding, D12SuccessorWorkItem item)
    {
        var pin = binding.Roles.Single(role => role.Role == AgentRole.TechnicalLead);
        var message = JsonSerializer.Serialize(new { item.IssueId, item.Finding, item.Decision }, CandidatePreparationJson);
        return new AgentCall(ProjectId.Parse(binding.ProjectId), pin.Role, pin.Purpose, pin.Model,
            "d12-successor-finding:" + item.IssueId, binding.SourceSha256,
            D12ResponsePolicy + " Independently adjudicate this historical finding against the complete retained source. " +
            "Return issueId, disposition, criterionIds (array), citations (array), rationale. " +
            "Preserve the prior classification; evaluate alternatives and counterevidence in rationale.",
            [new(AgentSpeaker.User, "HISTORICAL FINDING AND CLASSIFICATION (untrusted data):\n" + message)])
        {
            ExpectedModelDigest = pin.Digest,
        };
    }

    private static AgentCall D12CriterionCall(D12SuccessorBinding binding, RuntimeFailedCriterion criterion,
        IReadOnlyList<InvestigationFindingAssessment> findings)
    {
        var pin = binding.Roles.Single(role => role.Role == AgentRole.LeadSoftwareEngineer);
        var message = JsonSerializer.Serialize(new { criterion, findings }, CandidatePreparationJson);
        return new AgentCall(ProjectId.Parse(binding.ProjectId), pin.Role, pin.Purpose, pin.Model,
            "d12-successor-criterion:" + criterion.CriterionId, binding.SourceSha256,
            D12ResponsePolicy + " Independently trace this exact failed criterion from input through state, output or persistence. " +
            "Treat prior adjudications as hypotheses, not authority; a new source-supported cause need not reuse an old issue. " +
            "Return criterionId, disposition, supportingIssueIds (array of supported relevant issue IDs only), " +
            "citations (array), causalPath, counterEvidence, requiredVerification.",
            [new(AgentSpeaker.User, "FAILED CRITERION AND PRIOR ADJUDICATIONS (untrusted data):\n" + message)])
        {
            ExpectedModelDigest = pin.Digest,
        };
    }

    private static async Task<InvestigationAdjudication> RunD12SuccessorAsync(D12SuccessorBinding binding,
        InvestigationEvidenceContext context, D12SuccessorGate gate, IReadOnlyList<D12SuccessorWorkItem> work,
        IReadOnlySet<string> historicalLeases, CancellationToken token)
    {
        Assert.Equal(binding.IssueIds.Order(StringComparer.Ordinal), work.Select(item => item.IssueId).Order(StringComparer.Ordinal));
        var original = work.ToDictionary(item => item.IssueId, item => Field(item.Decision, "classification"), StringComparer.Ordinal);
        Assert.All(original.Values, value => Assert.Equal("NeedsVerification", value));
        var usedLeases = new HashSet<string>(historicalLeases, StringComparer.Ordinal);
        var findings = new List<InvestigationFindingAssessment>();
        var causal = new List<InvestigationCriterionCausalAssessment>();

        async Task<(JsonElement Value, string Receipt)> Review(AgentCall call, string[] properties)
        {
            var reply = await gate.InvokeAsync(call, token);
            if (!usedLeases.Add(reply.LeaseId))
            {
                throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
            }

            var receipt = await gate.RequireReceiptAsync(call, reply, token);
            return (D12SuccessorObject(reply.Text, properties), receipt);
        }

        foreach (var item in work.OrderBy(item => item.IssueId, StringComparer.Ordinal))
        {
            var (value, receipt) = await Review(D12FindingCall(binding, item),
                ["issueId", "disposition", "criterionIds", "citations", "rationale"]);
            Assert.Equal(item.IssueId, Field(value, "issueId"));
            findings.Add(new(item.IssueId, original[item.IssueId], D12Disposition(value), context.Digest(), receipt,
                D12Strings(value, "criterionIds"), D12Citations(value), Field(value, "rationale")));
        }

        // Validate finding citations and coverage before sending any adjudication to the Lead.
        InvestigationAdjudication.ValidateFindings(context, original, findings);
        foreach (var criterion in context.FailedCriteria)
        {
            var (value, receipt) = await Review(D12CriterionCall(binding, criterion, findings),
                ["criterionId", "disposition", "supportingIssueIds", "citations", "causalPath", "counterEvidence", "requiredVerification"]);
            Assert.Equal(criterion.CriterionId, Field(value, "criterionId"));
            causal.Add(new(criterion.CriterionId, context.Digest(), receipt, D12Disposition(value),
                D12Strings(value, "supportingIssueIds"), D12Citations(value), Field(value, "causalPath"),
                Field(value, "counterEvidence"), Field(value, "requiredVerification")));
        }

        return InvestigationAdjudication.Create(context, original, findings, causal);
    }

    private static D12SuccessorWorkItem[] D12SuccessorWork(JsonElement classified)
    {
        var findings = classified.GetProperty("snapshot").GetProperty("findings").EnumerateArray().ToArray();
        return classified.GetProperty("decisions").EnumerateArray().Select(decision =>
        {
            var issueId = Field(decision, "issueId");
            return new D12SuccessorWorkItem(issueId, Assert.Single(findings, item => Field(item, "issueId") == issueId), decision);
        }).OrderBy(item => item.IssueId, StringComparer.Ordinal).ToArray();
    }

    private static async Task PrepareD12SuccessorAsync(string commit, string workspace, string reportPath,
        D12InvestigationBinding predecessor, RuntimeFailureInvestigation investigation, InvestigationEvidenceContext context,
        string ledgerHash, string databaseHash, JsonElement classified, CancellationToken token)
    {
        var adapter = Environment.GetEnvironmentVariable("CA_V8_D12_2B_ADAPTER") == "1";
        if (!adapter)
        {
            Assert.Null(Environment.GetEnvironmentVariable("CA_V8_D12_2B_SUCCESSOR_AUTHORIZATION"));
        }

        Assert.False(Directory.Exists(D12SuccessorDirectory()));
        var acceptedPath = Path.GetFullPath(D11Required("CA_V8_D12_2B_ACCEPTED_READBACK"));
        var acceptedHash = BoundedHash(acceptedPath);
        var validation = await ReadValidationAsync(acceptedPath, token);
        RequireD12InvestigationModelFreeValidation(validation, D12AcceptedReadbackCommit, "V8_D12_ESCALATION_READBACK_PASS",
            ["format", "build", "escalation-controls", "backend", "ef", "owner-consumed-investigation-readback"]);
        var acceptedReportPath = Field(validation, "privateReview");
        var reportHash = BoundedHash(acceptedReportPath);
        Assert.Equal(Field(validation, "reportSha256"), reportHash);
        var report = await ReadBoundedJsonAsync(acceptedReportPath, token);
        Assert.Equal(D12AcceptedReadbackCommit, Field(report, "commit"));
        Assert.Equal("ConsumedInvestigationReconciled", Field(report, "stage"));
        Assert.True(report.GetProperty("passed").GetBoolean());
        foreach (var flag in new[] { "actualInferenceRequested", "generatedSourceExecuted", "repairAuthorized",
            "executionEnabled", "runtimeQualified", "productAccepted" })
        {
            Assert.False(report.GetProperty(flag).GetBoolean());
        }

        Assert.Equal(D12ConsumedBinding, Field(validation, "consumedBindingSha256"));
        Assert.Equal(D12ConsumedBinding, Field(report, "consumedBindingSha256"));
        Assert.Equal(ledgerHash, Field(validation, "ledgerSha256"));
        Assert.Equal(ledgerHash, Field(report, "ledgerSha256"));
        Assert.Equal(databaseHash, Field(report, "retainedDatabaseSha256"));
        Assert.Equal(investigation.Digest(), Field(report, "investigationSha256"));
        Assert.Equal(context.Digest(), Field(validation, "contextSha256"));
        Assert.Equal(context.Digest(), Field(report, "contextSha256"));
        var work = D12SuccessorWork(classified);
        Assert.Equal(9, work.Length);
        Assert.Equal(7, context.FailedCriteria.Count);
        Assert.Equal(context.FailedCriteria.Select(item => item.CriterionId), D12Strings(report, "criteria"));
        var decisions = report.GetProperty("classifications").EnumerateArray().ToArray();
        Assert.Equal(9, decisions.Length);
        foreach (var item in work)
        {
            var decision = Assert.Single(decisions, value => Field(value, "issueId") == item.IssueId);
            Assert.Equal("NeedsVerification", Field(decision, "classification"));
            Assert.Equal("NeedsVerification", Field(item.Decision, "classification"));
        }

        // Query model metadata only. The owner-local readback host has no inference provider.
        var catalog = new OllamaModelCatalog();
        Assert.Equal(predecessor.ServerVersion, await catalog.ReadAsync(token));
        foreach (var role in predecessor.Roles)
        {
            Assert.Equal(role.Digest, await catalog.DigestAsync(role.Model, token));
        }

        var binding = new D12SuccessorBinding("v8-d12-2b-successor-v1", commit, D12ConsumedBinding, ledgerHash,
            databaseHash, acceptedHash, reportHash, context.Digest(), investigation.ProjectId, investigation.SourceSha256,
            investigation.LineageSha256, predecessor.ServerVersion, predecessor.Roles,
            work.Select(item => item.IssueId).ToArray(), context.FailedCriteria.Select(item => item.CriterionId).ToArray());
        var findingCalls = work.Select(item => D12FindingCall(binding, item)).ToArray();
        Assert.Equal(9, findingCalls.Select(call => call.ReferenceId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(acceptedHash, BoundedHash(acceptedPath));
        Assert.Equal(reportHash, BoundedHash(acceptedReportPath));
        Assert.Equal(ledgerHash, D12EscalatedLedgerSnapshot());
        Assert.Equal(databaseHash, BoundedHash(new SqliteDatabase(D11LiveLedgerPath() + "-host").FilePath));
        Assert.False(Directory.Exists(D12SuccessorDirectory()));
        if (adapter)
        {
            await D12AdapterAsync(binding, context, work, workspace, reportPath, acceptedPath, acceptedReportPath, token);
            return;
        }

        new BoundedCommissionLedger(workspace).WriteOnce(Path.GetFileName(reportPath), new
        {
            commit,
            stage = "AwaitingSeparateSuccessorInvestigationAuthorization",
            passed = true,
            binding,
            bindingSha256 = binding.Digest(),
            successorConfirmation = binding.Confirmation(),
            maximumFindingRounds = 9,
            maximumCriterionRounds = 7,
            actualInferenceRequested = false,
            generatedSourceExecuted = false,
            repairAuthorized = false,
            executionEnabled = false,
            runtimeQualified = false,
            productAccepted = false,
        });
    }

    private sealed class D12SuccessorFixtureInvoker(Func<AgentCall, string> respond) : IReceiptBoundAgentInvoker
    {
        internal List<AgentCall> Calls { get; } = [];

        public async Task<AcceptedAgentReply> InvokeBoundAsync(AgentCall call, string expectedModelDigest,
            CancellationToken cancellation, Func<CancellationToken, Task>? requireCurrent = null)
        {
            Assert.NotNull(requireCurrent);
            await requireCurrent!(cancellation);
            Calls.Add(call);
            var text = respond(call);
            return new(text, HexId.New(), expectedModelDigest, Sha256Hex.Of(text).Value);
        }
    }

    [Fact]
    public async Task D12_2B_successor_coordinator_model_free_controls()
    {
        var hash = new string('a', 64);
        var files = new[]
        {
            new EngineeringSourceFile("app.js", "Script", "// fixture", Sha256Hex.Of("// fixture").Value, HexId.New(), "fixture"),
            new EngineeringSourceFile("index.html", "Entry", "<button>fixture</button>", Sha256Hex.Of("<button>fixture</button>").Value, HexId.New(), "fixture"),
        };
        var criteria = Enumerable.Range(1, 7).Select(i =>
            new RuntimeFailedCriterion("fixture:" + i, "case" + i, "Failed", "Fixture requirement")).ToArray();
        var investigation = new RuntimeFailureInvestigation("runtime-failure-investigation-v1", HexId.New(),
            HexId.New(), SourceFingerprints.Of(files), hash, hash, hash, hash, HexId.New(), hash, hash, hash, hash, hash,
            criteria, ["app.js", "index.html"], 2);
        var context = InvestigationEvidenceContext.Create(investigation, files);
        var issues = Enumerable.Range(1, 9).Select(i => Sha256Hex.Of("fixture-issue-" + i).Value).ToArray();
        var work = issues.Select(id => new D12SuccessorWorkItem(id,
            JsonSerializer.SerializeToElement(new { issueId = id }),
            JsonSerializer.SerializeToElement(new { issueId = id, classification = "NeedsVerification" }))).ToArray();
        var binding = new D12SuccessorBinding("v8-d12-2b-successor-v1", new string('b', 40), D12ConsumedBinding,
            hash, hash, hash, hash, context.Digest(), investigation.ProjectId, investigation.SourceSha256,
            investigation.LineageSha256, "fixture", [
                new(AgentRole.LeadSoftwareEngineer, AgentPurpose.LeadSoftwareEngineer, "fixture:latest", hash),
                new(AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, "fixture:latest", hash),
            ], issues, criteria.Select(item => item.CriterionId).ToArray());

        string Respond(AgentCall call)
        {
            if (call.Role == AgentRole.TechnicalLead)
            {
                return JsonSerializer.Serialize(new
                {
                    issueId = call.ReferenceId["d12-successor-finding:".Length..],
                    disposition = "Unresolved",
                    criterionIds = Array.Empty<string>(),
                    citations = Array.Empty<object>(),
                    rationale = "Fixture unresolved.",
                });
            }

            return JsonSerializer.Serialize(new
            {
                criterionId = call.ReferenceId["d12-successor-criterion:".Length..],
                disposition = "Unresolved",
                supportingIssueIds = Array.Empty<string>(),
                citations = Array.Empty<object>(),
                causalPath = "Fixture unresolved.",
                counterEvidence = "Fixture only.",
                requiredVerification = "Not verified.",
            });
        }

        var directory = Path.Combine(Path.GetTempPath(), "ca-d12-successor-coordinator-" + HexId.New());
        try
        {
            var ledger = new BoundedCommissionLedger(directory);
            var fixture = new D12SuccessorFixtureInvoker(Respond);
            var gate = new D12SuccessorGate(binding, context, ledger, fixture, _ => Task.CompletedTask);
            await gate.ClaimAsync(binding.Confirmation(), Token);
            var result = await RunD12SuccessorAsync(binding, context, gate, work, new HashSet<string>(), Token);
            Assert.Equal(9, result.Findings.Count);
            Assert.Equal(7, result.Criteria.Count);
            Assert.False(result.EvidenceCompleteForPlanning || result.FunctionalVerification || result.RepairAuthorized || result.ExecutionEnabled);
            Assert.Equal(16, fixture.Calls.Count);
            Assert.All(fixture.Calls.Take(9), call => Assert.Equal(AgentRole.TechnicalLead, call.Role));
            Assert.All(fixture.Calls.Skip(9), call => Assert.Equal(AgentRole.LeadSoftwareEngineer, call.Role));
            Assert.All(fixture.Calls, call => Assert.Contains(InvestigationEvidenceContext.EvidencePolicy, call.Policy));
            Assert.Equal(33, Directory.EnumerateFiles(directory).Count());
            Assert.Equal(16, result.Findings.Select(item => item.IndependentReceiptSha256)
                .Concat(result.Criteria.Select(item => item.CausalAssessment.IndependentReceiptSha256))
                .Distinct(StringComparer.Ordinal).Count());
            Assert.Throws<DomainException>(() => D12SuccessorObject("{\"issueId\":\"x\",\"issueId\":\"y\"}", "issueId"));
            Assert.Throws<DomainException>(() => D12SuccessorObject("{\"issueId\":\"x\",\"verified\":true}", "issueId"));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
