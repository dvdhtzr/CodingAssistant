using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private sealed record D12CausalCohortOutcome(string CriterionId, string BindingSha256,
        string ReadbackSha256, string Status, int Rounds);

    // Qualification-only coordinator. No live caller is exposed in this increment.
    private static async Task<IReadOnlyList<D12CausalCohortOutcome>> RunD12CausalCohortAsync(
        string localData, D12CausalCohortBinding cohort, string confirmation,
        IReadOnlyList<D12CausalCommissionBinding> bindings, InvestigationEvidenceContext context,
        BehavioralAssertionProjection assertions, D12CausalLeaseReader reader, InferenceGate inference,
        IChatClientFactory clients, IModelCatalog catalog, Func<CancellationToken, Task> requireCurrent,
        CancellationToken cancellation, Action<string>? recordOwnerEntry = null)
    {
        cohort.Validate();
        if (bindings.Count != cohort.Slots.Length ||
            !bindings.Select(b => b.CriterionId).SequenceEqual(cohort.Slots.Select(s => s.CriterionId)) ||
            !context.FailedCriteria.Select(c => c.CriterionId).ToHashSet(StringComparer.Ordinal)
                .SetEquals(cohort.Slots.Select(s => s.CriterionId)))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        for (var i = 0; i < bindings.Count; i++)
        {
            var binding = bindings[i];
            var slot = cohort.Slots[i];
            var read = CausalInvestigationReadbackService.Review(context, assertions, binding.CriterionId, []);
            var prompt = CausalInvestigationPrompt.Build(context, assertions, binding.CriterionId, []);
            if (binding.Digest() != slot.BindingSha256 || prompt.Digest() != slot.InitialPromptSha256 ||
                binding.Model != cohort.Model || binding.ModelDigest != cohort.ModelDigest ||
                binding.ContextSha256 != read.ContextSha256 || binding.CatalogSha256 != read.CatalogSha256 ||
                binding.AssertionProjectionSha256 != read.AssertionProjectionSha256 || binding.SchemaSha256 != prompt.SchemaSha256 ||
                binding.HistoricalReadbackSha256 != bindings[0].HistoricalReadbackSha256 ||
                binding.SourceSha256 != bindings[0].SourceSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            reader.RequireBaseline(binding);
        }

        await requireCurrent(cancellation);
        reader.RequireCohortReferences([]);
        if (await catalog.DigestAsync(cohort.Model, cancellation) != cohort.ModelDigest)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        cancellation.ThrowIfCancellationRequested();
        var claim = new D12CausalCohortClaim(localData, cohort);
        claim.Claim(confirmation);
        var root = D12CausalFixedDirectory(localData, cohort.HistoricalLiveSha256);
        var terminal = new BoundedCommissionLedger(root);
        var outcomes = new List<D12CausalCohortOutcome>();
        var references = new HashSet<string>(StringComparer.Ordinal);
        var receipts = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            recordOwnerEntry?.Invoke(root);
            foreach (var binding in bindings)
            {
                var slot = cohort.Slots.Single(s => s.CriterionId == binding.CriterionId);
                var directory = claim.RequireSlot(slot.CriterionId, slot.BindingSha256, slot.InitialPromptSha256);
                async Task Current(CancellationToken token)
                {
                    await requireCurrent(token);
                    _ = claim.RequireSlot(slot.CriterionId, slot.BindingSha256, slot.InitialPromptSha256);
                    reader.RequireBaseline(binding);
                    token.ThrowIfCancellationRequested();
                }

                await Current(cancellation);
                var commission = new D12CausalCommission(binding, context, assertions, new BoundedCommissionLedger(directory));
                // The exact cohort claim delegates only its pinned criterion slot.
                commission.Claim(binding.Confirmation());
                var read = commission.ReadPersistent(reader);
                while (read.NextAssignment is { } next)
                {
                    reader.RequireCohortReferences(references);
                    if (references.Count >= cohort.MaximumRounds || next.Round > CausalInvestigationProtocol.MaximumRounds)
                    {
                        throw new DomainException(ErrorCode.InvalidState);
                    }

                    var expectedReference = "d12.3-causal:" + binding.Digest() + ":" + next.Digest();
                    read = await commission.DispatchPersistentAsync(reader, inference, clients, catalog,
                        slot.InitialPromptSha256, Current, cancellation);
                    var latest = read.Rounds[^1];
                    if (latest.AssignmentSha256 != next.Digest() || latest.Round != next.Round ||
                        !references.Add(expectedReference) || !receipts.Add(latest.ReceiptSha256))
                    {
                        throw new DomainException(ErrorCode.SourceChanged);
                    }

                    reader.RequireCohortReferences(references);
                }

                if (read.Status is not ("AwaitingIndependentSemanticReview" or "ExhaustedUnresolved") ||
                    read.SemanticSufficiencyEstablished || read.RepairAuthorized || read.ExecutionEnabled)
                {
                    throw new DomainException(ErrorCode.InvalidState);
                }

                outcomes.Add(new(binding.CriterionId, binding.Digest(), read.Digest(), read.Status, read.Rounds.Count));
            }

            await requireCurrent(cancellation);
            foreach (var binding in bindings)
            {
                var slot = cohort.Slots.Single(s => s.CriterionId == binding.CriterionId);
                var directory = claim.RequireSlot(slot.CriterionId, slot.BindingSha256, slot.InitialPromptSha256);
                var reopened = new D12CausalCommission(binding, context, assertions, new BoundedCommissionLedger(directory));
                var outcome = outcomes.Single(o => o.CriterionId == binding.CriterionId);
                if (reopened.ReadPersistent(reader).Digest() != outcome.ReadbackSha256)
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }
            }

            reader.RequireCohortReferences(references);
            terminal.WriteOnce("cohort.terminal.json", new
            {
                bindingSha256 = cohort.Digest(),
                status = "AwaitingIndependentSemanticAdjudication",
                outcomes,
                rounds = references.Count,
                semanticSufficiencyEstablished = false,
                repairAuthorized = false,
                executionEnabled = false,
            });
            return outcomes.AsReadOnly();
        }
        catch (Exception error)
        {
            // A consumed or torn cohort is never reopened for dispatch.
            // Keep every existing admission and receipt, including invalid replies.
            terminal.WriteOnce("cohort.terminal.json", new
            {
                bindingSha256 = cohort.Digest(),
                status = "StoppedUnresolved",
                completedOutcomes = outcomes,
                completedRounds = references.Count,
                failureType = error.GetType().Name,
                semanticSufficiencyEstablished = false,
                repairAuthorized = false,
                executionEnabled = false,
            });
            throw;
        }
    }

    [Fact]
    public async Task D12_3_causal_cohort_orchestration_controls()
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
            [new("workflow:1", "workflow", "Failed", "Finish."), new("workflow:2", "workflow", "Failed", "Finish again.")],
            [new("main.js", hash, source)]);
        var assertions = new BehavioralAssertionProjection("fixture", Sha256Hex.Of("fixture evaluator").Value,
            [new("workflow", 1, 5, [new(new("ClickExactButton", "p", "Finish"), 2)], [])]);
        const string model = "fixture:latest";
        const string unresolved = """{"decision":"Unresolved","selectedIds":[],"consideredCounterevidenceIds":[]}""";
        var first = CausalInvestigationProtocol.ReconstructAssignment(context, assertions, "workflow:1", 1);
        var complete = JsonSerializer.Serialize(new
        {
            decision = "ReviewCandidates",
            selectedIds = first.CandidateIds,
            consideredCounterevidenceIds = first.CounterevidenceIds,
        });
        var catalog = new FixedCatalog([model]);
        var digest = Assert.IsType<string>(await catalog.DigestAsync(model, Token));
        foreach (var malformed in new[] { false, true })
        {
            var local = Path.Combine(Path.GetTempPath(), "ca-d12-orchestration-" + HexId.New());
            try
            {
                using var fixture = TestHost.Open(Path.Combine(local, "host"), retainDataDirectory: true,
                    qualificationServices: services => services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory()));
                var project = (await fixture.SeedProjectAsync()).Id;
                var contexts = fixture.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                var baseline = D12CausalLeaseReader.Capture(contexts, project);
                var reader = new D12CausalLeaseReader(contexts, baseline);
                var inference = fixture.Services.GetRequiredService<InferenceGate>();
                var bindings = context.FailedCriteria.Select(criterion =>
                {
                    var read = CausalInvestigationReadbackService.Review(context, assertions, criterion.CriterionId, []);
                    return new D12CausalCommissionBinding(hash, read.ContextSha256, read.CatalogSha256,
                        read.AssertionProjectionSha256, criterion.CriterionId, project.Value, hash, model, digest,
                        CanonicalJson.Hash(CausalInvestigationProtocol.ResponseSchema).Value, baseline.LeaseSha256);
                }).ToArray();
                var slots = bindings.Select(binding => new D12CausalCohortSlot(binding.CriterionId, binding.Digest(),
                    CausalInvestigationPrompt.Build(context, assertions, binding.CriterionId, []).Digest())).ToArray();
                var cohort = new D12CausalCohortBinding(new string('a', 40), hash, hash, hash, hash, hash,
                    model, digest, "0.40.21", slots, 6);
                using var transport = new CausalFixtureTransport(round => malformed ? "not JSON" : round == 1 ? complete : unresolved);
                var clients = new CausalFixtureFactory(transport);
                Task Current(CancellationToken token)
                {
                    token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }

                Task<IReadOnlyList<D12CausalCohortOutcome>> Run(string confirmation) =>
                    RunD12CausalCohortAsync(local, cohort, confirmation, bindings, context, assertions,
                        reader, inference, clients, catalog, Current, Token);

                var root = D12CausalFixedDirectory(local, hash);
                await Assert.ThrowsAsync<DomainException>(() => Run("wrong"));
                Assert.False(Path.Exists(root));
                Assert.Empty(transport.Bodies);
                if (malformed)
                {
                    await Assert.ThrowsAsync<DomainException>(() => Run(cohort.Confirmation()));
                    Assert.Single(transport.Bodies);
                    var receipt = Path.Combine(root, Sha256Hex.Of("workflow:1").Value, "round-1.receipt.json");
                    Assert.True(File.Exists(receipt));
                    Assert.False(Path.Exists(Path.Combine(root, Sha256Hex.Of("workflow:2").Value)));
                }
                else
                {
                    var results = await Run(cohort.Confirmation());
                    Assert.Equal(2, results.Count);
                    Assert.Equal("AwaitingIndependentSemanticReview", results[0].Status);
                    Assert.Equal(1, results[0].Rounds);
                    Assert.Equal("ExhaustedUnresolved", results[1].Status);
                    Assert.Equal(3, results[1].Rounds);
                    Assert.Equal(4, transport.Bodies.Count);
                }

                var terminal = await ReadBoundedJsonAsync(Path.Combine(root, "cohort.terminal.json"), Token);
                Assert.Equal(malformed ? "StoppedUnresolved" : "AwaitingIndependentSemanticAdjudication", Field(terminal, "status"));
                Assert.False(terminal.GetProperty("executionEnabled").GetBoolean());
                Assert.False(terminal.GetProperty("repairAuthorized").GetBoolean());
                var count = transport.Bodies.Count;
                await Assert.ThrowsAsync<DomainException>(() => Run(cohort.Confirmation()));
                Assert.Equal(count, transport.Bodies.Count);
                await using var db = await contexts.CreateDbContextAsync(Token);
                Assert.Equal(baseline.LeaseIds.Length + count, await db.InferenceLeases.CountAsync(l => l.ProjectId == project, Token));
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (Directory.Exists(local))
                {
                    Directory.Delete(local, recursive: true);
                }
            }
        }
    }
}
