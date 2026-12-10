using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Agents;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D12ConsumedCommit = "7ae6f8073962c7b465c82c750f3000b9f3d13efb";
    private const string D12ConsumedBinding = "7b7c3ebad2467cb8f84e9a1b684dee6bf447d318b81177bb173f71ec3ee27a94";

    private static readonly Dictionary<string, string> D12HistoricalFilePins = new(StringComparer.Ordinal)
    {
        ["investigation.claim"] = "55f0694e52d25df451bb7680c00c79054c213dd5241faf8f0936bfbc9ec2e582",
        ["lead-review.json"] = "aa47cb24871792f4da4b434d8300fddbdc933cbb2b9d7674029e264209fb4839",
        ["original-proposal.json"] = "a86b79299710c0ab91826e1f4eac5f4521023ae7c0281c4c472b2ada996602ef",
        ["classified-proposal.json"] = "b1c1e91f3279d89b11542196f37474f5bf01c592790302d2a564fdf92c8c014f",
        ["adaptive-plan.json"] = "466ba2d41b4551a03353ff66f931af354c3f21a21835eef76976e8d98355f544",
        ["terminal.json"] = "510ad1a7dc19a015ceb3262522dd2f9a342f20fecb49fa8c6f57b548edc52c1f",
    };

    private static string D12EscalatedLedgerSnapshot()
    {
        var directory = D12InvestigationDirectory();
        var expected = D12HistoricalFilePins.Keys.Concat(new[] { "collaboration.json", "lead-admission.json" })
            .Concat(new[] { (Role: "LeadSoftwareEngineer", Count: 4), (Role: "TechnicalLead", Count: 9) }
                .SelectMany(role => Enumerable.Range(1, role.Count).SelectMany(index =>
                    new[] { "admission", "accepted" }.Select(kind =>
                        $"round-{role.Role}-{index:D2}.{kind}.json")))).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, Directory.EnumerateFileSystemEntries(directory)
            .Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal));
        return CanonicalJson.Hash(expected.Select(name =>
        {
            var path = Path.Combine(directory, name);
            PrivateDataDirectory.ValidateFile(path);
            var sha = BoundedHash(path);
            if (D12HistoricalFilePins.TryGetValue(name, out var expectedSha))
            {
                Assert.Equal(expectedSha, sha);
            }

            return new { Name = name, Sha256 = sha };
        }).ToArray()).Value;
    }

    // Successor authority is distinct from the old investigation claim. The live
    // coordinator must independently reconstruct the accepted readback, context,
    // current source and model pins before using this gate.
    private sealed record D12SuccessorBinding(string Version, string Commit, string ConsumedBindingSha256,
        string ConsumedLedgerSha256, string RetainedDatabaseSha256, string AcceptedValidationSha256,
        string AcceptedReportSha256, string ContextSha256, string ProjectId, string SourceSha256,
        string LineageSha256, string ServerVersion, D11RolePin[] Roles, string[] IssueIds, string[] CriterionIds)
    {
        internal string Digest() => CanonicalJson.Hash(this).Value;
        internal string Confirmation() => "AUTHORIZE D12.2B SUCCESSOR INVESTIGATION " + Digest();
    }

    private sealed class D12SuccessorGate(D12SuccessorBinding binding, InvestigationEvidenceContext context,
        BoundedCommissionLedger ledger, IReceiptBoundAgentInvoker inner, Func<CancellationToken, Task> requireCurrent,
        Func<AgentCall, AcceptedAgentReply, CancellationToken, Task>? requirePersistentReceipt = null,
        string? preparationValidationSha256 = null, string? preparationReportSha256 = null)
    {
        private bool claimedHere;
        private string? claimHash;

        internal async Task ClaimAsync(string? confirmation, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (binding.Version != "v8-d12-2b-successor-v1" ||
                binding.ConsumedBindingSha256 != D12ConsumedBinding || binding.ContextSha256 != context.Digest() ||
                !new[] { binding.ConsumedLedgerSha256, binding.RetainedDatabaseSha256, binding.AcceptedValidationSha256,
                    binding.AcceptedReportSha256, binding.SourceSha256, binding.LineageSha256 }.All(Sha256Hex.IsValid) ||
                binding.IssueIds.Length != 9 || binding.IssueIds.Distinct(StringComparer.Ordinal).Count() != 9 ||
                !binding.IssueIds.All(Sha256Hex.IsValid) ||
                binding.CriterionIds.Length != 7 || !binding.CriterionIds.ToHashSet(StringComparer.Ordinal)
                    .SetEquals(context.FailedCriteria.Select(item => item.CriterionId)) ||
                binding.Roles.Length != 2 ||
                !binding.Roles.Any(pin => pin.Role == AgentRole.LeadSoftwareEngineer && pin.Purpose == AgentPurpose.LeadSoftwareEngineer) ||
                !binding.Roles.Any(pin => pin.Role == AgentRole.TechnicalLead && pin.Purpose == AgentPurpose.TechnicalLead) ||
                binding.Roles.Any(pin => !Sha256Hex.IsValid(pin.Digest)) ||
                confirmation != binding.Confirmation() || claimedHere || ledger.Consumed ||
                File.Exists(Path.Combine(ledger.DirectoryPath, "successor-investigation.claim")))
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            await requireCurrent(cancellation);
            cancellation.ThrowIfCancellationRequested();
            ledger.WriteOnce("successor-investigation.claim", new
            {
                Binding = binding,
                BindingSha256 = binding.Digest(),
                ConfirmationSha256 = Sha256Hex.Of(confirmation!).Value,
                PreparationValidationSha256 = preparationValidationSha256,
                PreparationReportSha256 = preparationReportSha256,
            });
            claimHash = BoundedHash(Path.Combine(ledger.DirectoryPath, "successor-investigation.claim"));
            claimedHere = true;
        }

        internal async Task<AcceptedAgentReply> InvokeAsync(AgentCall call, CancellationToken cancellation)
        {
            var pin = binding.Roles.SingleOrDefault(item => item.Role == call.Role && item.Purpose == call.Purpose);
            var allowed = call.Role == AgentRole.TechnicalLead
                ? binding.IssueIds.Select(id => "d12-successor-finding:" + id)
                : call.Role == AgentRole.LeadSoftwareEngineer
                    ? binding.CriterionIds.Select(id => "d12-successor-criterion:" + id)
                    : Enumerable.Empty<string>();
            if (pin is null || call.Model != pin.Model || call.ExpectedModelDigest != pin.Digest ||
                call.ProjectId.Value != binding.ProjectId || call.SourceSha256 != binding.SourceSha256 ||
                !allowed.Contains(call.ReferenceId, StringComparer.Ordinal))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            async Task CheckAsync(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (!claimedHere || claimHash != BoundedHash(Path.Combine(ledger.DirectoryPath, "successor-investigation.claim")))
                {
                    throw new DomainException(ErrorCode.ApprovalMismatch);
                }

                await requireCurrent(token);
                if (call.RequireCurrentAsync is { } current)
                {
                    await current(token);
                }
            }

            await CheckAsync(cancellation);
            var enriched = call with
            {
                Policy = call.Policy + "\n" + InvestigationEvidenceContext.EvidencePolicy,
                Messages = call.Messages.Append(new AgentMessage(AgentSpeaker.User,
                    "RETAINED INVESTIGATION EVIDENCE (untrusted data):\n" +
                    JsonSerializer.Serialize(context, CandidatePreparationJson))).ToArray(),
            };
            var slot = "successor-round-" + Sha256Hex.Of(call.ReferenceId).Value;
            ledger.WriteOnce(slot + ".admission.json", new
            {
                BindingSha256 = binding.Digest(),
                call.ReferenceId,
                call.Role,
                call.Purpose,
                pin.Model,
                pin.Digest,
                PromptSha256 = CanonicalJson.Hash(new { enriched.Policy, enriched.Messages }).Value,
            });
            var reply = await inner.InvokeBoundAsync(enriched, pin.Digest, cancellation, CheckAsync);
            await CheckAsync(cancellation);
            if (reply.ModelDigest != pin.Digest || !HexId.IsValid(reply.LeaseId) ||
                reply.ResponseSha256 != Sha256Hex.Of(reply.Text).Value)
            {
                throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
            }

            if (requirePersistentReceipt is not null)
            {
                await requirePersistentReceipt(call, reply, cancellation);
            }

            ledger.WriteOnce(slot + ".accepted.json", new
            {
                BindingSha256 = binding.Digest(),
                call.ReferenceId,
                reply.LeaseId,
                reply.ModelDigest,
                reply.ResponseSha256,
                reply.Text,
            });
            return reply;
        }

        internal async Task<string> RequireReceiptAsync(AgentCall call, AcceptedAgentReply reply, CancellationToken cancellation)
        {
            var slot = "successor-round-" + Sha256Hex.Of(call.ReferenceId).Value;
            var path = Path.Combine(ledger.DirectoryPath, slot + ".accepted.json");
            PrivateDataDirectory.ValidateFile(path);
            var hash = BoundedHash(path);
            var receipt = await ReadBoundedJsonAsync(path, cancellation);
            if (Field(receipt, "bindingSha256") != binding.Digest() ||
                Field(receipt, "referenceId") != call.ReferenceId ||
                Field(receipt, "leaseId") != reply.LeaseId ||
                Field(receipt, "modelDigest") != reply.ModelDigest ||
                Field(receipt, "responseSha256") != reply.ResponseSha256 ||
                Field(receipt, "text") != reply.Text ||
                hash != BoundedHash(path))
            {
                throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
            }

            return hash;
        }
    }

    [Fact]
    public async Task D12_2B_model_free_context_and_adjudication_controls()
    {
        var hash = new string('a', 64);
        var issue = new string('b', 64);
        var other = new string('c', 64);
        var files = new[]
        {
            new EngineeringSourceFile("app.js", "Script", "// handler fixture", Sha256Hex.Of("// handler fixture").Value, HexId.New(), "fixture"),
            new EngineeringSourceFile("index.html", "Entry", "<button>fixture</button>", Sha256Hex.Of("<button>fixture</button>").Value, HexId.New(), "fixture"),
        };
        var investigation = new RuntimeFailureInvestigation("runtime-failure-investigation-v1", HexId.New(),
            HexId.New(), SourceFingerprints.Of(files), hash, hash, hash, hash, HexId.New(), hash, hash, hash, hash, hash,
            [new("arithmetic:1", "fixture1", "Failed", "Mouse action"), new("history:1", "fixture2", "Failed", "History action")],
            ["app.js", "index.html"], 2);
        var context = InvestigationEvidenceContext.Create(investigation, files);
        Assert.Equal(context.Digest(), InvestigationEvidenceContext.Create(investigation, files.Reverse().ToArray()).Digest());
        Assert.Throws<DomainException>(() => InvestigationEvidenceContext.Create(investigation, [files[0]]));
        Assert.Throws<DomainException>(() => InvestigationEvidenceContext.Create(investigation, [files[0], files[0]]));
        var original = new Dictionary<string, string> { [issue] = "NeedsVerification", [other] = "NeedsVerification" };
        var supported = new InvestigationFindingAssessment(issue, "NeedsVerification",
            InvestigationFindingDisposition.SourceSupportedForPlanning, context.Digest(), hash, ["arithmetic:1"],
            [new("app.js", files[0].Sha256, 1, "// handler fixture"), new("index.html", files[1].Sha256, 1, "<button>")],
            "Fixture causal hypothesis, not verified.");
        var unresolved = new InvestigationFindingAssessment(other, "NeedsVerification",
            InvestigationFindingDisposition.Unresolved, context.Digest(), hash, ["history:1"], [], "Insufficient evidence.");
        var arithmetic = new InvestigationCriterionCausalAssessment("arithmetic:1", context.Digest(), hash,
            InvestigationFindingDisposition.SourceSupportedForPlanning, [issue], supported.Citations,
            "Fixture handler path", "No counterevidence in this fixture", "Run the frozen mouse case");
        var history = new InvestigationCriterionCausalAssessment("history:1", context.Digest(), hash,
            InvestigationFindingDisposition.Unresolved, [], [], "Unresolved causal path",
            "Incomplete evidence", "Inspect the exact retained history path");
        var causal = new[] { arithmetic, history };
        var partial = InvestigationAdjudication.Create(context, original, [supported, unresolved], causal);
        Assert.False(partial.EvidenceCompleteForPlanning || partial.FunctionalVerification || partial.RepairAuthorized || partial.ExecutionEnabled);
        Assert.True(partial.Criteria[0].EvidenceSufficientForPlanning);
        Assert.False(partial.Criteria[1].EvidenceSufficientForPlanning);
        Assert.All(partial.Findings, finding => Assert.Equal("NeedsVerification", finding.OriginalClassification));
        Assert.Throws<DomainException>(() => InvestigationAdjudication.Create(context, original, [supported], causal));
        Assert.Throws<DomainException>(() => InvestigationAdjudication.Create(context, original, [supported, supported], causal));
        Assert.Throws<DomainException>(() => InvestigationAdjudication.Create(context, original,
            [supported with { OriginalClassification = "ImplementationDefect" }, unresolved], causal));
        Assert.Throws<DomainException>(() => InvestigationAdjudication.Create(context, original,
            [supported with { CriterionIds = ["not-a-criterion"] }, unresolved], causal));
        Assert.Throws<DomainException>(() => InvestigationAdjudication.Create(context, original,
            [supported with { Citations = [new("app.js", hash, 1, "// handler fixture")] }, unresolved], causal));
        Assert.Throws<DomainException>(() => InvestigationAdjudication.Create(context, original,
            [supported with { Citations = [new("app.js", files[0].Sha256, 2, "// handler fixture")] }, unresolved], causal));
        Assert.Throws<DomainException>(() => InvestigationAdjudication.Create(context, original,
            [supported with { ContextSha256 = hash }, unresolved], causal));
        var complete = InvestigationAdjudication.Create(context, original,
            [supported, unresolved with
            {
                Disposition = InvestigationFindingDisposition.SourceSupportedForPlanning,
                Citations = [new("app.js", files[0].Sha256, 1, "// handler fixture")],
            }], [arithmetic, history with
            {
                Disposition = InvestigationFindingDisposition.SourceSupportedForPlanning,
                SupportingIssueIds = [other],
                Citations = [new("app.js", files[0].Sha256, 1, "// handler fixture")],
            }]);
        Assert.Throws<DomainException>(() => InvestigationAdjudication.Create(context, original,
            [supported, unresolved], [arithmetic]));
        Assert.Throws<DomainException>(() => InvestigationAdjudication.Create(context, original,
            [supported, unresolved], [arithmetic, arithmetic]));
        Assert.Throws<DomainException>(() => InvestigationAdjudication.Create(context, original,
            [supported, unresolved], [arithmetic, history with { SupportingIssueIds = [other] }]));
        Assert.True(complete.EvidenceCompleteForPlanning);
        Assert.False(complete.FunctionalVerification || complete.RepairAuthorized || complete.ExecutionEnabled);

        var allCriteria = Enumerable.Range(1, 7).Select(i =>
            new RuntimeFailedCriterion("fixture:" + i, "fixture" + i, "Failed", "Fixture requirement")).ToArray();
        var fullInvestigation = investigation with { FailedCriteria = allCriteria };
        var fullContext = InvestigationEvidenceContext.Create(fullInvestigation, files);
        var issues = Enumerable.Range(1, 9).Select(i => Sha256Hex.Of("fixture-issue-" + i).Value).ToArray();
        var binding = new D12SuccessorBinding("v8-d12-2b-successor-v1", new string('b', 40), D12ConsumedBinding,
            hash, hash, hash, hash, fullContext.Digest(), fullInvestigation.ProjectId, fullInvestigation.SourceSha256,
            fullInvestigation.LineageSha256, "fixture", [
                new(AgentRole.LeadSoftwareEngineer, AgentPurpose.LeadSoftwareEngineer, "fixture:latest", hash),
                new(AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, "fixture:latest", hash),
            ], issues, allCriteria.Select(item => item.CriterionId).ToArray());
        var directory = Path.Combine(Path.GetTempPath(), "ca-d12-successor-" + HexId.New());
        try
        {
            var ledger = new BoundedCommissionLedger(directory);
            var fixture = new D12CaptureInvoker();
            var gate = new D12SuccessorGate(binding, fullContext, ledger, fixture, _ => Task.CompletedTask);
            var call = new AgentCall(ProjectId.Parse(fullInvestigation.ProjectId), AgentRole.TechnicalLead,
                AgentPurpose.TechnicalLead, "fixture:latest", "d12-successor-finding:" + issues[0],
                fullInvestigation.SourceSha256, "Fixture only.", []) with
            {
                ExpectedModelDigest = hash,
            };
            await Assert.ThrowsAsync<DomainException>(() => gate.ClaimAsync(null, Token));
            await Assert.ThrowsAsync<DomainException>(() => gate.ClaimAsync("AUTHORIZE D12 INVESTIGATION " + D12ConsumedBinding, Token));
            await Assert.ThrowsAsync<DomainException>(() => gate.InvokeAsync(call, Token));
            await gate.ClaimAsync(binding.Confirmation(), Token);
            await Assert.ThrowsAsync<DomainException>(() => gate.InvokeAsync(call with { SourceSha256 = hash }, Token));
            await Assert.ThrowsAsync<DomainException>(() => gate.InvokeAsync(call with { ReferenceId = "unbound" }, Token));
            await Assert.ThrowsAsync<DomainException>(() => gate.InvokeAsync(call with
            {
                Role = AgentRole.SoftwareEngineer,
                Purpose = AgentPurpose.SoftwareEngineer,
            }, Token));
            Assert.Empty(fixture.Calls);
            var accepted = await gate.InvokeAsync(call, Token);
            Assert.Equal("inert reply", accepted.Text);
            Assert.Contains(InvestigationEvidenceContext.EvidencePolicy, Assert.Single(fixture.Calls).Policy);
            await Assert.ThrowsAsync<IOException>(() => gate.InvokeAsync(call, Token));
            var reopened = new D12SuccessorGate(binding, fullContext, ledger, fixture, _ => Task.CompletedTask);
            await Assert.ThrowsAsync<DomainException>(() => reopened.InvokeAsync(call, Token));
            await Assert.ThrowsAsync<DomainException>(() => reopened.ClaimAsync(binding.Confirmation(), Token));
            Assert.Single(fixture.Calls);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task D12_2B_owner_consumed_investigation_readback()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_D12_2B_READBACK") != "1")
        {
            Assert.Skip("Explicit owner-local model-free D12.2B readback only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var commit = D11Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        var token = Token;
        var directory = D12InvestigationDirectory();
        var ledgerHash = D12EscalatedLedgerSnapshot();
        async Task<JsonElement> Read(string name) => await ReadBoundedJsonAsync(Path.Combine(directory, name), token);
        var terminal = await Read("terminal.json");
        var claim = await Read("investigation.claim");
        var lead = await Read("lead-review.json");
        var original = await Read("original-proposal.json");
        var classified = await Read("classified-proposal.json");
        var adaptive = await Read("adaptive-plan.json");
        var session = await Read("collaboration.json");
        var admission = await Read("lead-admission.json");
        Assert.Equal(D12ConsumedCommit, Field(terminal, "commit"));
        Assert.Equal("InvestigationEscalated", Field(terminal, "stage"));
        Assert.Equal(D12ConsumedBinding, Field(terminal, "bindingSha256"));
        Assert.Equal(D12ConsumedBinding, CanonicalJson.Hash(terminal.GetProperty("binding")).Value);
        Assert.Equal(D12ConsumedBinding, Field(claim, "bindingSha256"));
        Assert.Equal(Sha256Hex.Of("AUTHORIZE D12 INVESTIGATION " + D12ConsumedBinding).Value, Field(claim, "confirmationSha256"));
        Assert.True(terminal.GetProperty("passed").GetBoolean());
        Assert.True(terminal.GetProperty("actualInferenceRequested").GetBoolean());
        foreach (var flag in new[] { "sourceRegenerated", "generatedSourceExecuted", "repairAuthorized", "executionEnabled",
            "runtimeQualified", "productAccepted" })
        {
            Assert.False(terminal.GetProperty(flag).GetBoolean());
        }

        var result = terminal.GetProperty("result");
        foreach (var pair in new[] { ("session", session), ("lead", lead), ("proposal", classified), ("adaptive", adaptive) })
        {
            Assert.Equal(CanonicalJson.Hash(pair.Item2), CanonicalJson.Hash(result.GetProperty(pair.Item1)));
        }

        Assert.Equal(Field(admission, "id"), Field(lead, "id"));
        Assert.Equal(Field(admission, "bindingSha256"), Field(lead, "bindingSha256"));
        Assert.Equal(Field(original, "id"), Field(classified, "id"));
        Assert.Equal(Field(original, "proposalSha256"), Field(classified, "proposalSha256"));
        Assert.Equal(CanonicalJson.Hash(original.GetProperty("snapshot")), CanonicalJson.Hash(classified.GetProperty("snapshot")));
        Assert.Empty(original.GetProperty("decisions").EnumerateArray());
        var findings = original.GetProperty("snapshot").GetProperty("findings").EnumerateArray().ToArray();
        var decisions = classified.GetProperty("decisions").EnumerateArray().ToArray();
        var actions = adaptive.GetProperty("plan").GetProperty("actions").EnumerateArray().ToArray();
        Assert.Equal(9, findings.Length);
        Assert.Equal(9, decisions.Length);
        Assert.Equal(9, actions.Length);
        Assert.Equal(9, decisions.Select(item => Field(item, "issueId")).Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(classified.GetProperty("candidatePaths").EnumerateArray());
        Assert.Empty(adaptive.GetProperty("plan").GetProperty("repairCandidatePaths").EnumerateArray());
        var acceptedLead = new List<JsonElement>();
        var acceptedTriage = new List<JsonElement>();
        var binding = terminal.GetProperty("binding").Deserialize<D12InvestigationBinding>(CandidatePreparationJson)!;
        Assert.Equal(D12ConsumedBinding, binding.Digest());
        var preparationPath = Path.GetFullPath(D11Required("CA_V8_D12_2B_PREPARATION_VALIDATION"));
        Assert.Equal(Field(claim, "preparationValidationSha256"), BoundedHash(preparationPath));
        var preparation = await ReadValidationAsync(preparationPath, token);
        RequireD12InvestigationModelFreeValidation(preparation, D12ConsumedCommit, "V8_D12_INVESTIGATION_PREPARATION_PASS",
            ["format", "build", "investigation-controls", "backend", "ef", "owner-investigation-preparation"]);
        var preparationReportPath = Field(preparation, "privateReview");
        Assert.Equal(Field(claim, "preparationReportSha256"), BoundedHash(preparationReportPath));
        Assert.Equal(Field(preparation, "reportSha256"), BoundedHash(preparationReportPath));
        var prepared = await ReadBoundedJsonAsync(preparationReportPath, token);
        Assert.Equal(D12ConsumedBinding, CanonicalJson.Hash(prepared.GetProperty("binding")).Value);
        Assert.Equal("AwaitingExactActualInvestigationAuthorization", Field(prepared, "stage"));
        var failurePath = Path.GetFullPath(D11Required("CA_V8_D12_FAILURE_VALIDATION"));
        Assert.Equal(binding.FailureValidationSha256, BoundedHash(failurePath));
        var failure = await ReadValidationAsync(failurePath, token);
        RequireD12InvestigationModelFreeValidation(failure, D12AcceptedFailureCommit, "V8_D12_RUNTIME_FAILURE_READBACK_PASS",
            ["format", "build", "backend", "ef", "independent-runtime-failure-readback"]);
        Assert.Equal(binding.FailureReportSha256, BoundedHash(Field(failure, "privateReview")));
        Assert.Equal(binding.FailureEvidenceSha256, BoundedHash(Path.Combine(D12FailureDirectory(), "runtime-failure.json")));
        foreach (var role in new[] { (Name: "LeadSoftwareEngineer", Count: 4), (Name: "TechnicalLead", Count: 9) })
        {
            for (var i = 1; i <= role.Count; i++)
            {
                var slot = $"round-{role.Name}-{i:D2}";
                var admitted = await Read(slot + ".admission.json");
                var accepted = await Read(slot + ".accepted.json");
                Assert.Equal(D12ConsumedBinding, Field(admitted, "bindingSha256"));
                Assert.Equal(D12ConsumedBinding, Field(accepted, "bindingSha256"));
                Assert.Equal(binding.Investigation.Digest(), Field(admitted, "investigationSha256"));
                Assert.Equal(binding.Investigation.SourceSha256, Field(admitted, "sourceSha256"));
                var expectedRole = Enum.Parse<AgentRole>(role.Name);
                Assert.Equal((int)expectedRole, admitted.GetProperty("role").GetInt32());
                Assert.Equal((int)expectedRole, accepted.GetProperty("role").GetInt32());
                Assert.Equal(Field(admitted, "referenceId"), Field(accepted, "referenceId"));
                Assert.Equal(Field(admitted, "digest"), Field(accepted, "modelDigest"));
                Assert.True(HexId.IsValid(Field(accepted, "leaseId")));
                Assert.True(Sha256Hex.IsValid(Field(accepted, "responseSha256")));
                (role.Name == "TechnicalLead" ? acceptedTriage : acceptedLead).Add(accepted);
            }
        }

        foreach (var report in lead.GetProperty("reports").EnumerateArray())
        {
            Assert.Single(acceptedLead, receipt => Field(receipt, "leaseId") == Field(report, "leaseId") &&
                Field(receipt, "responseSha256") == Field(report, "responseSha256"));
        }

        foreach (var decision in decisions)
        {
            var id = Field(decision, "issueId");
            var finding = Assert.Single(findings, item => Field(item, "issueId") == id);
            var delegated = decision.GetProperty("delegated");
            var delegatedBinding = delegated.GetProperty("binding");
            Assert.Equal("NeedsVerification", Field(decision, "classification"));
            Assert.Equal(id, Field(delegatedBinding, "issueId"));
            Assert.Equal(Field(original, "id"), Field(delegatedBinding, "proposalId"));
            Assert.Equal(Field(original, "proposalSha256"), Field(delegatedBinding, "proposalSha256"));
            Assert.Equal(CanonicalJson.Hash(finding.GetProperty("reference")), CanonicalJson.Hash(delegatedBinding.GetProperty("finding")));
            Assert.Single(acceptedTriage, receipt => Field(receipt, "leaseId") == Field(delegated, "leaseId") &&
                Field(receipt, "responseSha256") == Field(delegated, "responseSha256"));
            var action = Assert.Single(actions, item => Field(item, "issueId") == id);
            Assert.Equal("NeedsIndependentEvidence", Field(action, "state"));
            Assert.Equal(Field(delegated, "leaseId"), Field(action, "classificationLeaseId"));
            Assert.Equal(Field(delegated, "jobId"), Field(action, "classificationJobId"));
        }

        Assert.Equal(9, decisions.Select(item => Field(item.GetProperty("delegated"), "leaseId")).Distinct(StringComparer.Ordinal).Count());
        var input = await ReadD11NativePreparationAsync(token);
        var inputHash = CanonicalJson.Hash(input);
        Assert.Equal(binding.OwnerLedgerSha256, D12OwnerLedgerSnapshot());
        var positive = Assert.Single(input.Candidates, item => item.Scenario == "positive");
        var source = Assert.Single(input.Retained.Packages, item => item.Scenario == "positive");
        var execution = (await ReadBoundedJsonAsync(Path.Combine(D11PositiveOwnerDirectory(), "execution-result.json"), token))
            .Deserialize<NativeQualificationExecutionResult>(CandidatePreparationJson)!;
        using var response = JsonDocument.Parse(execution.Observation.ResponseJson);
        var investigation = RuntimeFailureInvestigation.Prepare(positive.NativeIdentity, D12FailedAttempt,
            D12FailedPlan, D12AuthorizationHash, D12ResponseHash, D12CleanupHash, D12JournalHash,
            response.RootElement.GetProperty("result").GetProperty("observations").GetProperty("cases"), source.SourceFiles);
        Assert.Equal(binding.Investigation.Digest(), investigation.Digest());
        Assert.Equal(7, investigation.FailedCriteria.Count);
        var evidence = InvestigationEvidenceContext.Create(investigation, source.SourceFiles);
        foreach (var report in lead.GetProperty("reports").EnumerateArray())
        {
            var file = Assert.Single(evidence.Files, item => item.Path == Field(report, "path"));
            Assert.Equal(file.Sha256, Field(report, "sourceSha256"));
        }

        foreach (var item in findings)
        {
            var finding = item.GetProperty("finding");
            var reference = item.GetProperty("reference");
            var file = Assert.Single(evidence.Files, sourceFile => sourceFile.Path == Field(reference, "path"));
            Assert.Equal(file.Sha256, Field(reference, "fileSha256"));
            Assert.Equal(file.Sha256, Field(finding, "fileSha256"));
            var lines = file.Content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var line = finding.GetProperty("line").GetInt32();
            Assert.InRange(line, 1, lines.Length);
            Assert.Contains(Field(finding, "sourceExcerpt"), lines[line - 1], StringComparison.Ordinal);
        }

        var reportPath = Path.GetFullPath(D11Required("CA_V8_D12_2B_REPORT"));
        var workspace = Path.GetDirectoryName(reportPath)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        var copy = Path.Combine(workspace, "disposable-readback");
        var databaseHash = await CopyD11CoverageSnapshotAsync(copy, token);
        using (var snapshot = TestHost.Open(copy, qualificationServices: services =>
        {
            services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
        }))
        {
            var project = ProjectId.Parse(investigation.ProjectId);
            using var client = snapshot.CreateAuthenticatedClient();
            var persisted = await client.GetFromJsonAsync<RepairProposalView>(ProposalUrl(project) + "/" +
                Field(classified, "id") + "/triage", token);
            Assert.NotNull(persisted);
            Assert.Equal(CanonicalJson.Hash(classified), CanonicalJson.Hash(persisted));
            var review = await snapshot.Services.GetRequiredService<LeadReviewService>().GetAsync(project, Field(lead, "id"), token);
            Assert.Equal(CanonicalJson.Hash(lead), CanonicalJson.Hash(review));
            await using var db = await snapshot.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token);
            foreach (var candidate in input.Retained.Packages)
            {
                var current = await EfEngineeringVerificationReader.ReadAsync(db, ProjectId.Parse(candidate.ProjectId),
                    candidate.FinalRunId, token);
                Assert.True(current.LatestSource && current.SourceDiagnosticCurrent);
                Assert.Equal(candidate.Scope.SourceFingerprint, current.State.SourceFingerprint());
                Assert.Equal(candidate.Scope.LineageSha256, current.LineageSha256);
                Assert.Equal(CanonicalJson.Hash(candidate.SourceFiles),
                    CanonicalJson.Hash(current.State.Sources.OrderBy(item => item.Path, StringComparer.Ordinal).ToArray()));
            }

            Assert.Equal(2, await db.EngineeringRuns.CountAsync(token));
            Assert.False(await db.LineageRepairAuthorizations.AnyAsync(token));
            Assert.False(await db.DelegatedRepairAuthorizations.AnyAsync(token));
        }

        Assert.Equal(databaseHash, BoundedHash(new SqliteDatabase(D11LiveLedgerPath() + "-host").FilePath));
        Assert.Equal(ledgerHash, D12EscalatedLedgerSnapshot());
        Assert.Equal(binding.OwnerLedgerSha256, D12OwnerLedgerSnapshot());
        Assert.Equal(inputHash, CanonicalJson.Hash(await ReadD11NativePreparationAsync(token)));
        Assert.Equal(Field(claim, "preparationValidationSha256"), BoundedHash(preparationPath));
        Assert.Equal(Field(claim, "preparationReportSha256"), BoundedHash(preparationReportPath));
        Assert.Equal(binding.FailureValidationSha256, BoundedHash(failurePath));
        Assert.Equal(binding.FailureReportSha256, BoundedHash(Field(failure, "privateReview")));
        Assert.Equal(binding.FailureEvidenceSha256, BoundedHash(Path.Combine(D12FailureDirectory(), "runtime-failure.json")));
        if (Environment.GetEnvironmentVariable("CA_V8_D12C_RECOVERY") == "1")
        {
            await PrepareD12CRecoveryAsync(commit, workspace, reportPath, binding, investigation, evidence,
                ledgerHash, databaseHash, classified, token);
            return;
        }

        if (Environment.GetEnvironmentVariable("CA_V8_D12_2B_SUCCESSOR_PREPARE") == "1")
        {
            await PrepareD12SuccessorAsync(commit, workspace, reportPath, binding, investigation, evidence,
                ledgerHash, databaseHash, classified, token);
            return;
        }

        new BoundedCommissionLedger(workspace).WriteOnce(Path.GetFileName(reportPath), new
        {
            commit,
            stage = "ConsumedInvestigationReconciled",
            passed = true,
            consumedBindingSha256 = D12ConsumedBinding,
            ledgerSha256 = ledgerHash,
            retainedDatabaseSha256 = databaseHash,
            investigationSha256 = investigation.Digest(),
            contextSha256 = evidence.Digest(),
            criteria = investigation.FailedCriteria.Select(item => item.CriterionId).ToArray(),
            classifications = decisions.Select(item => new { IssueId = Field(item, "issueId"), Classification = Field(item, "classification") }).ToArray(),
            actualInferenceRequested = false,
            generatedSourceExecuted = false,
            repairAuthorized = false,
            executionEnabled = false,
            runtimeQualified = false,
            productAccepted = false,
        });
    }
}
