using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Execution;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Extensions.AI;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    // Owner-local commissioning adapter only. No model dispatch, HTTP route,
    // job scheduling, source mutation or production admission is provided here.
    private sealed record D12CausalCommissionBinding(string HistoricalReadbackSha256, string ContextSha256,
        string CatalogSha256, string AssertionProjectionSha256, string CriterionId, string Project,
        string SourceSha256, string Model, string ModelDigest, string SchemaSha256, string BaselineLeaseSha256)
    {
        internal string Digest() => CanonicalJson.Hash(this).Value;
        internal string Confirmation() => "AUTHORIZE D12.3 CAUSAL COMMISSION " + Digest();
    }

    private sealed record D12CausalAdmission(string BindingSha256, string AssignmentSha256, string ReferenceId,
        string PromptSha256);

    private sealed record D12CausalReceipt(string BindingSha256, D12CausalAdmission Admission,
        AcceptedAgentReply Reply);

    private sealed class D12CausalCommission(D12CausalCommissionBinding binding,
        InvestigationEvidenceContext context, BehavioralAssertionProjection assertions, BoundedCommissionLedger ledger)
    {
        private bool claimedHere;
        private string? claimHash;
        private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

        private CausalInvestigationReadback Reconstruct(IReadOnlyList<CausalRetainedRound> rounds)
        {
            var read = CausalInvestigationReadbackService.Review(context, assertions, binding.CriterionId, rounds);
            if (read.ContextSha256 != binding.ContextSha256 || read.CatalogSha256 != binding.CatalogSha256 ||
                read.AssertionProjectionSha256 != binding.AssertionProjectionSha256 ||
                binding.SchemaSha256 != CanonicalJson.Hash(CausalInvestigationProtocol.ResponseSchema).Value ||
                !Sha256Hex.IsValid(binding.HistoricalReadbackSha256) || !Sha256Hex.IsValid(binding.SourceSha256) ||
                !Sha256Hex.IsValid(binding.ModelDigest) || !Sha256Hex.IsValid(binding.BaselineLeaseSha256) ||
                !HexId.IsValid(binding.Project))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return read;
        }

        private string PathFor(string name) => Path.Combine(ledger.DirectoryPath, name);

        private T Read<T>(string name) where T : class
        {
            var path = PathFor(name);
            PrivateDataDirectory.ValidateFile(path);
            if (new FileInfo(path).Length is < 1 or > 262144)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var bytes = File.ReadAllBytes(path);
            using var document = JsonDocument.Parse(bytes);
            if (!bytes.AsSpan().SequenceEqual(CanonicalJson.Canonicalize(document.RootElement)))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return document.RootElement.Deserialize<T>(json) ?? throw new DomainException(ErrorCode.SourceChanged);
        }

        internal void Claim(string confirmation)
        {
            _ = Reconstruct([]);
            if (confirmation != binding.Confirmation() || claimedHere)
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            if (ledger.Consumed)
            {
                throw new IOException("Causal commission already consumed.");
            }

            ledger.WriteOnce("causal.claim", binding);
            claimHash = BoundedHash(PathFor("causal.claim"));
            claimedHere = true;
        }

        private void RequireClaim(bool admission)
        {
            if (admission && (!claimedHere || claimHash != BoundedHash(PathFor("causal.claim"))))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            if (Read<D12CausalCommissionBinding>("causal.claim") != binding)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }

        private D12CausalAdmission Slot(CausalInvestigationAssignment assignment, IReadOnlyList<CausalRetainedRound> rounds)
        {
            var prompt = CausalInvestigationPrompt.Build(context, assertions, binding.CriterionId, rounds);
            if (prompt.AssignmentSha256 != assignment.Digest() || prompt.SchemaSha256 != binding.SchemaSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return new(binding.Digest(), assignment.Digest(),
                "d12.3-causal:" + binding.Digest() + ":" + assignment.Digest(), prompt.Digest());
        }

        private AgentCall ReceiptCall(D12CausalAdmission slot) => new(ProjectId.Parse(binding.Project),
            AgentRole.LeadSoftwareEngineer, AgentPurpose.CausalEvidenceSelection, binding.Model, slot.ReferenceId,
            binding.SourceSha256, "Receipt identity only; not an invocation.", [])
        {
            ExpectedModelDigest = binding.ModelDigest,
        };

        // Readback always checks the durable lease, not a caller assertion that
        // a receipt was accepted. The reader must be the trusted host DB query.
        internal CausalInvestigationReadback Readback(Func<string, InferenceLease> persistedLease) =>
            Readback(persistedLease, []);

        private CausalInvestigationReadback Readback(Func<string, InferenceLease> persistedLease, List<CausalRetainedRound> rounds)
        {
            RequireClaim(admission: false);
            var leases = new HashSet<string>(StringComparer.Ordinal);
            var read = Reconstruct(rounds);
            for (var round = 1; round <= CausalInvestigationProtocol.MaximumRounds; round++)
            {
                var admissionName = $"round-{round}.admission.json";
                var receiptName = $"round-{round}.receipt.json";
                if (!File.Exists(PathFor(admissionName)))
                {
                    if (File.Exists(PathFor(receiptName)) ||
                        Enumerable.Range(round + 1, CausalInvestigationProtocol.MaximumRounds - round)
                            .Any(later => File.Exists(PathFor($"round-{later}.admission.json")) ||
                                File.Exists(PathFor($"round-{later}.receipt.json"))))
                    {
                        throw new DomainException(ErrorCode.SourceChanged);
                    }

                    return read;
                }

                var next = read.NextAssignment ?? throw new DomainException(ErrorCode.InvalidState);
                var slot = Read<D12CausalAdmission>(admissionName);
                if (slot != Slot(next, rounds) || !File.Exists(PathFor(receiptName)))
                {
                    throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
                }

                var receipt = Read<D12CausalReceipt>(receiptName);
                if (receipt.BindingSha256 != binding.Digest() || receipt.Admission != slot ||
                    !HexId.IsValid(receipt.Reply.LeaseId) || !leases.Add(receipt.Reply.LeaseId))
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                RequireD12PersistentReceipt(persistedLease(receipt.Reply.LeaseId), ReceiptCall(slot), receipt.Reply);
                rounds.Add(new(slot.AssignmentSha256, CanonicalJson.Hash(receipt).Value,
                    receipt.Reply.ResponseSha256, receipt.Reply.Text));
                read = Reconstruct(rounds);
            }

            return read;
        }

        internal CausalInvestigationReadback ReadPersistent(D12CausalLeaseReader reader)
        {
            reader.RequireBaseline(binding);
            return Readback(reader.Read);
        }

        internal D12CausalAdmission AdmitPersistent(D12CausalLeaseReader reader)
        {
            reader.RequireBaseline(binding);
            return Admit(reader.Read);
        }

        internal void RecordPersistent(int round, D12CausalAdmission slot, AcceptedAgentReply reply,
            D12CausalLeaseReader reader)
        {
            reader.RequireBaseline(binding);
            Record(round, slot, reply, reader.Read);
        }

        internal D12CausalAdmission Admit(Func<string, InferenceLease> persistedLease)
        {
            RequireClaim(admission: true);
            var rounds = new List<CausalRetainedRound>();
            var assignment = Readback(persistedLease, rounds).NextAssignment ?? throw new DomainException(ErrorCode.InvalidState);
            var slot = Slot(assignment, rounds);
            ledger.WriteOnce($"round-{assignment.Round}.admission.json", slot);
            return slot;
        }

        // Owner qualification adapter only. The live entry must independently
        // establish the exact current evidence and consume a separate claim.
        internal async Task<CausalInvestigationReadback> DispatchPersistentAsync(D12CausalLeaseReader reader,
            InferenceGate inference, IChatClientFactory clients, IModelCatalog catalog, string expectedInitialPrompt,
            Func<CancellationToken, Task> requireCurrent, CancellationToken cancellation)
        {
            RequireClaim(admission: true);
            await requireCurrent(cancellation);
            reader.RequireBaseline(binding);
            var rounds = new List<CausalRetainedRound>();
            var assignment = Readback(reader.Read, rounds).NextAssignment ?? throw new DomainException(ErrorCode.InvalidState);
            var prompt = CausalInvestigationPrompt.Build(context, assertions, binding.CriterionId, rounds);
            if (assignment.Round == 1 && prompt.Digest() != expectedInitialPrompt)
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            if (await catalog.DigestAsync(binding.Model, cancellation) != binding.ModelDigest)
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            var slot = AdmitPersistent(reader);
            if (slot.PromptSha256 != prompt.Digest() || slot.AssignmentSha256 != prompt.AssignmentSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            reader.RequireUnusedReference(binding, slot.ReferenceId);
            var call = ReceiptCall(slot);
            await using var session = await inference.BeginAsync(
                new InferenceRequest(call.ProjectId, call.Role, call.ReferenceId, call.SourceSha256, call.Model), cancellation);
            await requireCurrent(cancellation);
            RequireClaim(admission: true);
            if (Read<D12CausalAdmission>($"round-{assignment.Round}.admission.json") != slot ||
                await catalog.DigestAsync(binding.Model, cancellation) != binding.ModelDigest)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            // Direct exact messages through the existing loopback client;
            // no generic agent policy injection or additional model turns.
            using var client = clients.Create(binding.Model, AgentPurpose.CausalEvidenceSelection);
            if (client is not OllamaChatClient)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            var messages = new[] { new ChatMessage(ChatRole.System, prompt.SystemInstructions) }
                .Concat(prompt.Messages.Select(message => new ChatMessage(ChatRole.User, message.Text))).ToArray();
            var reply = await client.GetResponseAsync(messages, cancellationToken: cancellation);
            var raw = reply.Text;
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > 32768)
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            await requireCurrent(cancellation);
            var after = await catalog.DigestAsync(binding.Model, cancellation);
            if (after != binding.ModelDigest)
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            cancellation.ThrowIfCancellationRequested();
            RequireClaim(admission: true);
            reader.RequireBaseline(binding);
            var response = Sha256Hex.Of(raw).Value;
            await session.CompleteAsync(new ResponseObservation(binding.ModelDigest, after, response));
            RecordPersistent(assignment.Round, slot, new AcceptedAgentReply(raw, session.Lease.Id,
                binding.ModelDigest, response), reader);
            return ReadPersistent(reader);
        }

        internal void Record(int round, D12CausalAdmission slot, AcceptedAgentReply reply,
            Func<string, InferenceLease> persistedLease)
        {
            RequireClaim(admission: true);
            if (round is < 1 or > CausalInvestigationProtocol.MaximumRounds ||
                Read<D12CausalAdmission>($"round-{round}.admission.json") != slot ||
                slot.BindingSha256 != binding.Digest() || !HexId.IsValid(reply.LeaseId) || reply.Text.Length > 32768)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            RequireD12PersistentReceipt(persistedLease(reply.LeaseId), ReceiptCall(slot), reply);
            // Persist transport acceptance before interpreting the response.
            // A malformed response or a torn admission is never replayed.
            ledger.WriteOnce($"round-{round}.receipt.json", new D12CausalReceipt(binding.Digest(), slot, reply));
            _ = Readback(persistedLease);
        }
    }

    [Fact]
    public void D12_3_causal_commission_controls()
    {
        var source = """
            let stage = '';
            function route(value) {
                if (value === 'Finish') {
                    finish();
                    return;
                }
            }
            function finish() {
                if (stage === '') {
                    return;
                }
            }
            """;
        var hash = Sha256Hex.Of(source).Value;
        var context = new InvestigationEvidenceContext(hash,
            [new("workflow:1", "workflow", "Failed", "Finish.")], [new("main.js", hash, source)]);
        var assertions = new BehavioralAssertionProjection("fixture", Sha256Hex.Of("fixture evaluator").Value,
            [new("workflow", 1, 5, [new(new("ClickExactButton", "p", "Finish"), 2)], [])]);
        var initial = CausalInvestigationReadbackService.Review(context, assertions, "workflow:1", []);
        var binding = new D12CausalCommissionBinding(hash, initial.ContextSha256, initial.CatalogSha256,
            initial.AssertionProjectionSha256, "workflow:1", HexId.New(), hash, "fixture:latest", hash,
            CanonicalJson.Hash(CausalInvestigationProtocol.ResponseSchema).Value, hash);
        var directory = Path.Combine(Path.GetTempPath(), "ca-d12-causal-" + HexId.New());
        var ledger = new BoundedCommissionLedger(directory);
        var leases = new Dictionary<string, InferenceLease>(StringComparer.Ordinal);
        InferenceLease Persistent(string id) => leases[id];
        AcceptedAgentReply Reply(D12CausalAdmission slot, string raw, bool accepted = true)
        {
            var lease = InferenceLease.Start(ProjectId.Parse(binding.Project), AgentRole.LeadSoftwareEngineer,
                slot.ReferenceId, hash, binding.Model, DateTimeOffset.UtcNow);
            var response = Sha256Hex.Of(raw).Value;
            lease.Observe(new ResponseObservation(hash, hash, response));
            if (accepted)
            {
                lease.Finish(InferenceLeaseState.ResponseAccepted, DateTimeOffset.UtcNow);
            }

            leases.Add(lease.Id, lease);
            return new(raw, lease.Id, hash, response);
        }

        try
        {
            var gate = new D12CausalCommission(binding, context, assertions, ledger);
            Assert.Throws<DomainException>(() => gate.Claim("wrong"));
            Assert.False(ledger.Consumed);
            gate.Claim(binding.Confirmation());
            var first = gate.Admit(Persistent);
            Assert.Throws<DomainException>(() => gate.Admit(Persistent));
            var restarted = new D12CausalCommission(binding, context, assertions, ledger);
            Assert.Throws<IOException>(() => restarted.Claim(binding.Confirmation()));
            Assert.Throws<DomainException>(() => restarted.Admit(Persistent));
            Assert.Throws<DomainException>(() => restarted.Readback(Persistent));
            const string incomplete = """{"decision":"Unresolved","selectedIds":[],"consideredCounterevidenceIds":[]}""";
            var active = Reply(first, incomplete, accepted: false);
            Assert.Throws<DomainException>(() => gate.Record(1, first, active, Persistent));
            var reply = Reply(first, incomplete);
            Assert.Throws<DomainException>(() => gate.Record(1, first, reply with { Text = "tampered" }, Persistent));
            gate.Record(1, first, reply, Persistent);
            Assert.Equal("CorrectionRequired", restarted.Readback(Persistent).Status);
            Assert.Throws<IOException>(() => gate.Record(1, first, reply, Persistent));
            var next = Assert.IsType<CausalInvestigationAssignment>(gate.Readback(Persistent).NextAssignment);
            var second = gate.Admit(Persistent);
            Assert.NotEqual(first.ReferenceId, second.ReferenceId);
            Assert.Throws<DomainException>(() => gate.Record(2, second, reply, Persistent));
            var complete = JsonSerializer.Serialize(new
            {
                decision = "ReviewCandidates",
                selectedIds = next.CandidateIds,
                consideredCounterevidenceIds = next.CounterevidenceIds,
            });
            gate.Record(2, second, Reply(second, complete), Persistent);
            var read = restarted.Readback(Persistent);
            Assert.Equal("AwaitingIndependentSemanticReview", read.Status);
            Assert.Equal(2, read.Rounds.Count);
            Assert.False(read.SemanticSufficiencyEstablished);
            Assert.False(read.RepairAuthorized);
            Assert.False(read.ExecutionEnabled);
            Assert.Throws<DomainException>(() => gate.Admit(Persistent));
            Assert.Throws<DomainException>(() => restarted.Admit(Persistent));
            var changed = new D12CausalCommission(binding with { ModelDigest = new string('b', 64) },
                context, assertions, ledger);
            Assert.Throws<DomainException>(() => changed.Readback(Persistent));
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
