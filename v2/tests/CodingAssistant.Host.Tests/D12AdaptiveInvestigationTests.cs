using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private sealed record AdaptiveFixtureBinding(AdaptiveInvestigationBinding Investigation,
        string Project, string SourceSha256, string BaselineSha256, string AuthorModel,
        string AdjudicatorModel, string EscalationModel)
    {
        internal string Digest() => CanonicalJson.Hash(this).Value;
    }

    private sealed record AdaptiveFixtureSlot(string BindingSha256, int Round, string Stage,
        string PromptSha256, string Model, string ModelDigest, string ReferenceId);

    private sealed record AdaptiveFixtureReceipt(AdaptiveFixtureSlot Slot, AcceptedAgentReply Reply);

    private sealed record AdaptiveFixtureReadback(AdaptiveInvestigationState State, AdaptiveFixtureSlot? Next);

    // Private model-free qualification adapter. The fixture consumes only a
    // disposable ledger, not an actual owner authorization. No dispatch API.
    private sealed class AdaptiveFixtureCommission(AdaptiveFixtureBinding binding,
        InvestigationEvidenceContext context, BehavioralAssertionProjection assertions, BoundedCommissionLedger ledger)
    {
        private bool openedHere;
        private AdaptiveFixtureSlot? outstanding;

        private string PathFor(string name) => Path.Combine(ledger.DirectoryPath, name);
        private static string Name(AdaptiveFixtureSlot slot) => $"{slot.Round}-{slot.Stage}";

        private T Read<T>(string name) where T : class
        {
            var path = PathFor(name);
            PrivateDataDirectory.ValidateFile(path);
            if (new FileInfo(path).Length is < 1 or > 2097152)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var bytes = File.ReadAllBytes(path);
            using var document = JsonDocument.Parse(bytes);
            if (!bytes.AsSpan().SequenceEqual(CanonicalJson.Canonicalize(document.RootElement)))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return document.RootElement.Deserialize<T>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new DomainException(ErrorCode.SourceChanged);
        }

        internal void Initialize(D12CausalLeaseReader reader)
        {
            reader.RequireBaseline(binding.Project, binding.BaselineSha256);
            reader.RequireCohortReferences([]);
            _ = AdaptiveInvestigationConvergence.Read(binding.Investigation, context, assertions, []);
            if (openedHere || Directory.Exists(ledger.DirectoryPath) && Directory.EnumerateFileSystemEntries(ledger.DirectoryPath).Any())
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            ledger.WriteOnce("adaptive.claim", binding);
            openedHere = true;
        }

        private AdaptiveFixtureSlot Slot(int round, string stage, string prompt, string model, string digest)
        {
            var reference = "d12.4-adaptive:" + CanonicalJson.Hash(new
            {
                binding = binding.Digest(),
                round,
                stage,
                prompt,
                model,
                digest,
            }).Value;
            return new(binding.Digest(), round, stage, prompt, model, digest, reference);
        }

        private void ValidateReceipt(AdaptiveFixtureSlot slot, AcceptedAgentReply reply, D12CausalLeaseReader reader)
        {
            var call = new AgentCall(ProjectId.Parse(binding.Project), AgentRole.LeadSoftwareEngineer,
                AgentPurpose.LeadSoftwareEngineer, slot.Model, slot.ReferenceId,
                binding.SourceSha256, "Fixture receipt identity only; never invoked.", [])
            {
                ExpectedModelDigest = slot.ModelDigest,
            };
            RequireD12PersistentReceipt(reader.ReadAdaptive(reply.LeaseId), call, reply);
        }

        internal AdaptiveFixtureReadback Readback(D12CausalLeaseReader reader)
        {
            reader.RequireBaseline(binding.Project, binding.BaselineSha256);
            if (Read<AdaptiveFixtureBinding>("adaptive.claim").Digest() != binding.Digest())
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var files = new HashSet<string>(StringComparer.Ordinal) { "adaptive.claim" };
            var references = new HashSet<string>(StringComparer.Ordinal);
            var leases = new HashSet<string>(StringComparer.Ordinal);
            var retained = new List<AdaptiveRetainedPair>();
            var plan = AdaptiveInvestigationConvergence.Read(binding.Investigation, context, assertions, retained);

            AdaptiveFixtureReadback Finish(AdaptiveFixtureSlot? next)
            {
                var actual = Directory.EnumerateFileSystemEntries(ledger.DirectoryPath)
                    .Select(p => Path.GetFileName(p)!).ToHashSet(StringComparer.Ordinal);
                if (!files.SetEquals(actual))
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                reader.RequireCohortReferences(references);
                return new(plan, next);
            }

            AcceptedAgentReply? ReadSlot(AdaptiveFixtureSlot slot)
            {
                var admission = Name(slot) + ".admission.json";
                var receiptName = Name(slot) + ".receipt.json";
                if (!File.Exists(PathFor(admission)))
                {
                    return null;
                }

                files.Add(admission);
                if (Read<AdaptiveFixtureSlot>(admission) != slot || !File.Exists(PathFor(receiptName)))
                {
                    throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
                }

                files.Add(receiptName);
                var receipt = Read<AdaptiveFixtureReceipt>(receiptName);
                if (receipt.Slot != slot || !references.Add(slot.ReferenceId) || !leases.Add(receipt.Reply.LeaseId))
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                ValidateReceipt(slot, receipt.Reply, reader);
                return receipt.Reply;
            }

            while (plan.Status is "InitialReviewRequired" or "TargetedCorrectionRequired")
            {
                var author = AdaptiveInvestigationConvergence.BuildAuthorPrompt(binding.Investigation, context, assertions, retained);
                var authorSlot = Slot(author.Round, "author", author.Digest(), binding.AuthorModel, binding.Investigation.Author.ModelSha256);
                var authored = ReadSlot(authorSlot);
                if (authored is null)
                {
                    return Finish(authorSlot);
                }

                var assignment = IndependentCausalAdjudication.Prepare(context, assertions, binding.Investigation.CriterionId,
                    authored.Text, binding.Investigation.Author, binding.Investigation.Adjudicator);
                var prompt = IndependentCausalAdjudication.BuildPrompt(assignment);
                var adjudicatorSlot = Slot(author.Round, "adjudicator", prompt.Digest(), binding.AdjudicatorModel,
                    binding.Investigation.Adjudicator.ModelSha256);
                var adjudicated = ReadSlot(adjudicatorSlot);
                if (adjudicated is null)
                {
                    return Finish(adjudicatorSlot);
                }

                retained.Add(new(author.Round, author.Digest(), authored.Text, prompt.Digest(), adjudicated.Text));
                plan = AdaptiveInvestigationConvergence.Read(binding.Investigation, context, assertions, retained);
            }

            if (plan.Status == "ReviewerEscalationRequired" && binding.Investigation.EscalationReviewer is { } reviewer)
            {
                var assignment = AdaptiveInvestigationConvergence.PrepareEscalation(binding.Investigation, context, assertions, retained);
                var prompt = IndependentCausalAdjudication.BuildPrompt(assignment);
                var slot = Slot(retained.Count, "escalation", prompt.Digest(), binding.EscalationModel, reviewer.ModelSha256);
                var reply = ReadSlot(slot);
                if (reply is null)
                {
                    return Finish(slot);
                }

                plan = AdaptiveInvestigationConvergence.ReadEscalation(binding.Investigation, context, assertions, retained, reply.Text);
            }

            return Finish(null);
        }

        internal AdaptiveFixtureSlot Admit(D12CausalLeaseReader reader)
        {
            if (!openedHere || outstanding is not null)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var next = Readback(reader).Next ?? throw new DomainException(ErrorCode.InvalidState);
            ledger.WriteOnce(Name(next) + ".admission.json", next);
            outstanding = next;
            return next;
        }

        internal AdaptiveFixtureReadback Record(AdaptiveFixtureSlot slot, AcceptedAgentReply reply, D12CausalLeaseReader reader)
        {
            if (!openedHere || outstanding != slot || Read<AdaptiveFixtureSlot>(Name(slot) + ".admission.json") != slot)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            ValidateReceipt(slot, reply, reader);
            // Preserve a transport-accepted response before any semantic parse.
            ledger.WriteOnce(Name(slot) + ".receipt.json", new AdaptiveFixtureReceipt(slot, reply));
            outstanding = null;
            return Readback(reader);
        }
    }

    [Fact]
    public async Task D12_4_durable_adaptive_receipts_and_escalation()
    {
        const string source = """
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
        var graph = StructuredCausalReasoning.Capture(context, assertions, "workflow:1");
        var raw = JsonSerializer.Serialize(new
        {
            snapshotSha256 = graph.Digest(),
            nodes = graph.Nodes.Select(n => new
            {
                observationSha256 = n.ObservationSha256,
                classification = n.Classification,
                disposition = "SupportedHypothesis",
                explanation = "Candidate explanation.",
                evidenceIds = n.EvidenceIds,
            }),
            relationships = Array.Empty<object>(),
            counterevidence = Array.Empty<object>(),
        });
        var author = new CausalReviewIdentity("author", Sha256Hex.Of("author-model").Value);
        var adjudicator = new CausalReviewIdentity("adjudicator", Sha256Hex.Of("adjudicator-model").Value);
        var escalation = new CausalReviewIdentity("escalation", Sha256Hex.Of("escalation-model").Value);
        var investigation = new AdaptiveInvestigationBinding(hash, context.Digest(), assertions.ProjectionSha256,
            "workflow:1", author, adjudicator, escalation);
        var directory = Path.Combine(Path.GetTempPath(), "ca-d12-adaptive-" + HexId.New());
        var database = Path.Combine(directory, "host");
        var ledger = new BoundedCommissionLedger(Path.Combine(directory, "commission"));

        string Verdict(CausalReviewIdentity reviewer, bool supported)
        {
            var assignment = IndependentCausalAdjudication.Prepare(context, assertions, "workflow:1", raw, author, reviewer);
            return JsonSerializer.Serialize(new
            {
                assignmentSha256 = assignment.Digest(),
                promptSha256 = IndependentCausalAdjudication.BuildPrompt(assignment).Digest(),
                verdicts = assignment.Obligations.Select(o => new
                {
                    obligationSha256 = o.ObligationSha256,
                    claimSha256 = o.ClaimSha256,
                    disposition = supported ? "SupportedWithLimitations" : "Unresolved",
                    rationale = supported ? "Synthetic agreement." : "Synthetic unresolved explanation.",
                    evidenceIds = o.EvidenceIds,
                }),
            });
        }

        try
        {
            D12CausalLeaseBaseline baseline;
            AdaptiveFixtureBinding binding;
            string finalDigest;
            string acceptedId;
            using (var fixture = TestHost.Open(database, retainDataDirectory: true, qualificationServices: services =>
            {
                services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
            }))
            {
                var project = (await fixture.SeedProjectAsync()).Id;
                var contexts = fixture.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                var store = fixture.Services.GetRequiredService<IInferenceLeaseStore>();
                baseline = D12CausalLeaseReader.Capture(contexts, project);
                binding = new(investigation, project.Value, hash, baseline.LeaseSha256,
                    "fixture-author:latest", "fixture-adjudicator:latest", "fixture-escalation:latest");
                var reader = new D12CausalLeaseReader(contexts, baseline);
                var gate = new AdaptiveFixtureCommission(binding, context, assertions, ledger);
                async Task<AcceptedAgentReply> Persist(AdaptiveFixtureSlot slot, string text)
                {
                    var lease = InferenceLease.Start(project, AgentRole.LeadSoftwareEngineer, slot.ReferenceId,
                        hash, slot.Model, DateTimeOffset.UtcNow);
                    ActivityEvent Event(string kind) => ActivityEvent.Create(project, kind, DateTimeOffset.UtcNow,
                        new ActivityDetails(ActivityActor.LeadSoftwareEngineer, ReferenceType: "OllamaRequest",
                            ReferenceId: lease.Id, SourceSha256: hash, Model: slot.Model));
                    await store.StartAsync(lease, Event("OllamaRequestStarted"), Token);
                    var response = Sha256Hex.Of(text).Value;
                    lease.Observe(new ResponseObservation(slot.ModelDigest, slot.ModelDigest, response));
                    lease.Finish(InferenceLeaseState.ResponseAccepted, DateTimeOffset.UtcNow);
                    Assert.True(await store.FinishAsync(lease, Event("OllamaResponseAccepted"), Token));
                    return new(text, lease.Id, slot.ModelDigest, response);
                }

                Assert.Throws<DomainException>(() => gate.Admit(reader));
                gate.Initialize(reader);
                var first = gate.Admit(reader);
                Assert.Equal("author", first.Stage);
                Assert.Throws<DomainException>(() => gate.Admit(reader));
                var reopened = new AdaptiveFixtureCommission(binding, context, assertions, ledger);
                Assert.Throws<DomainException>(() => reopened.Admit(reader));
                Assert.Throws<DomainException>(() => reopened.Readback(reader));
                var firstReply = await Persist(first, raw);
                acceptedId = firstReply.LeaseId;
                Assert.Throws<DomainException>(() => gate.Record(first, firstReply with { Text = "tampered" }, reader));
                Assert.Equal("adjudicator", gate.Record(first, firstReply, reader).Next!.Stage);
                var adjudication = gate.Admit(reader);
                Assert.Throws<DomainException>(() => gate.Record(adjudication, firstReply, reader));
                var firstResult = gate.Record(adjudication, await Persist(adjudication, Verdict(adjudicator, false)), reader);
                Assert.Equal("TargetedCorrectionRequired", firstResult.State.Status);
                var second = gate.Admit(reader);
                Assert.NotEqual(first.ReferenceId, second.ReferenceId);
                Assert.NotEqual(first.PromptSha256, second.PromptSha256);
                gate.Record(second, await Persist(second, raw), reader);
                var secondAdjudication = gate.Admit(reader);
                var stagnation = gate.Record(secondAdjudication,
                    await Persist(secondAdjudication, Verdict(adjudicator, false)), reader);
                Assert.Equal("ReviewerEscalationRequired", stagnation.State.Status);
                var escalated = gate.Admit(reader);
                Assert.Equal("escalation", escalated.Stage);
                Assert.Equal(escalation.ModelSha256, escalated.ModelDigest);
                var terminal = gate.Record(escalated, await Persist(escalated, Verdict(escalation, true)), reader);
                Assert.Equal("EscalationReviewedUnresolved", terminal.State.Status);
                Assert.Equal(stagnation.State.Targets.Select(t => t.Id), terminal.State.Targets.Select(t => t.Id));
                Assert.False(terminal.State.SemanticSufficiencyEstablished);
                Assert.False(terminal.State.ActualInferenceAuthorized);
                Assert.False(terminal.State.ExecutionEnabled);
                Assert.Null(terminal.Next);
                Assert.Throws<DomainException>(() => gate.Admit(reader));
                finalDigest = terminal.State.Digest();
            }

            using (var fixture = TestHost.Open(database, retainDataDirectory: true, qualificationServices: services =>
            {
                services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
            }))
            {
                var contexts = fixture.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                var reader = new D12CausalLeaseReader(contexts, baseline);
                var gate = new AdaptiveFixtureCommission(binding, context, assertions, ledger);
                Assert.Equal(finalDigest, gate.Readback(reader).State.Digest());
                Assert.Throws<DomainException>(() => gate.Admit(reader));
                await using var db = await contexts.CreateDbContextAsync(Token);
                var acceptedEvent = await db.ActivityEvents.SingleAsync(e => e.ReferenceId == acceptedId &&
                    e.Kind == "OllamaResponseAccepted", Token);
                db.ActivityEvents.Remove(acceptedEvent);
                await db.SaveChangesAsync(Token);
                Assert.Throws<DomainException>(() => gate.Readback(reader));
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
