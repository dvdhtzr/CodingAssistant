using System.Text;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private sealed record D12CausalOwnerEntryBinding(D12CausalCohortBinding Cohort, string OrchestrationValidationSha256,
        string OrchestrationReportSha256, string HistoricalInputsSha256)
    {
        internal string Digest() => CanonicalJson.Hash(this).Value;
        internal string Confirmation() => "AUTHORIZE D12.3 ACTUAL CAUSAL INVESTIGATION ONLY " + Digest();
    }

    private sealed class D12CausalPinnedClientFactory(D12CausalCohortBinding cohort) : IChatClientFactory
    {
        public Microsoft.Extensions.AI.IChatClient Create(string model, AgentPurpose purpose)
        {
            if (model != cohort.Model || purpose != AgentPurpose.CausalEvidenceSelection)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            return new OllamaChatClient(model, purpose, NullLogger<OllamaChatClient>.Instance);
        }
    }

    [Fact]
    public async Task D12_3_owner_causal_entry()
    {
        var output = Environment.GetEnvironmentVariable("CA_V8_D12_3_ENTRY_OUTPUT");
        if (string.IsNullOrEmpty(output))
        {
            Assert.Skip("Explicit owner-local evidence only.");
            return;
        }

        var mode = D11Required("CA_V8_D12_3_ENTRY_MODE");
        Assert.Contains(mode, new[] { "Preview", "Investigate" });
        var live = mode == "Investigate";
        var commit = D11Required("CA_V8_D12_3_ENTRY_COMMIT");
        var orchestrationPath = D11Required("CA_V8_D12_3_ENTRY_ORCHESTRATION");
        var orchestrationHash = BoundedHash(orchestrationPath);
        var validation = await ReadValidationAsync(orchestrationPath, Token);
        Assert.Equal("fa66b7d407ed989551e1652861c23614201b00c2", Field(validation, "commit"));
        Assert.Equal("Passed", Field(validation, "status"));
        Assert.Equal("V8_D12_CAUSAL_COHORT_ORCHESTRATION_PASS", Field(validation, "marker"));
        Assert.All(validation.GetProperty("stages").EnumerateArray(), stage =>
            Assert.Equal(0, stage.GetProperty("exitCode").GetInt32()));
        Assert.Contains(validation.GetProperty("stages").EnumerateArray(), stage =>
            Field(stage, "name") == "causal-cohort-orchestration");
        var reportPath = Field(validation, "privateCohortPreflight");
        var reportHash = BoundedHash(reportPath);
        Assert.Equal(Field(validation, "cohortPreflightSha256"), reportHash);
        var report = await ReadBoundedJsonAsync(reportPath, Token);
        Assert.Equal("ModelFreeCausalCohortPreflight", Field(report, "stage"));
        var prior = report.GetProperty("binding").Deserialize<D12CausalCohortBinding>(CandidatePreparationJson)!;
        Assert.Equal(Field(validation, "commit"), prior.Commit);
        Assert.Equal(prior.Digest(), Field(report, "bindingSha256"));
        Assert.Equal(prior.Digest(), Field(validation, "cohortBindingSha256"));
        Assert.Equal(prior.Digest(), CanonicalJson.Hash(report.GetProperty("binding")).Value);
        var preparationPath = Field(validation, "privatePreparation");
        var promptPath = Field(validation, "privatePromptManifest");
        Assert.Equal(prior.PreparationSha256, BoundedHash(preparationPath));
        Assert.Equal(prior.PromptManifestSha256, BoundedHash(promptPath));
        var prepared = await ReadBoundedJsonAsync(preparationPath, Token);
        var prompts = await ReadBoundedJsonAsync(promptPath, Token);
        Assert.Equal("ModelFreeCausalPreparation", Field(prepared, "stage"));
        Assert.Equal("ModelFreeCausalPromptManifest", Field(prompts, "stage"));
        foreach (var flag in new[] { "actualInferenceRequested", "generatedSourceExecuted", "repairAuthorized", "executionEnabled",
            "runtimeQualified", "productAccepted" })
        {
            Assert.False(validation.GetProperty(flag).GetBoolean());
            Assert.False(report.GetProperty(flag).GetBoolean());
            Assert.False(prepared.GetProperty(flag).GetBoolean());
        }

        var historical = validation.GetProperty("retainedHashes").EnumerateObject().ToDictionary(
            p => p.Name, p => p.Value.GetString()!, StringComparer.OrdinalIgnoreCase);
        string HistoricalPath(string hash) => Assert.Single(historical, pair => pair.Value == hash).Key;
        var packetPath = HistoricalPath(Field(prepared, "historicalPacketSha256"));
        var databasePath = HistoricalPath(prior.DatabaseSha256);
        var readbackPath = HistoricalPath(Field(prepared, "historicalReadbackSha256"));
        var packet = await ReadBoundedJsonAsync(packetPath, Token);
        Assert.Equal(prior.HistoricalLiveSha256, Field(packet, "liveSha256"));
        Assert.Equal(prior.DatabaseSha256, Field(packet, "actualDatabaseSha256"));
        Assert.Equal(16, packet.GetProperty("acceptedRounds").GetInt32());
        var context = packet.GetProperty("context").Deserialize<InvestigationEvidenceContext>(CandidatePreparationJson)!;
        Assert.Equal(Field(prepared, "contextSha256"), context.Digest());
        using var stream = typeof(BehavioralAssertionProjector).Assembly.GetManifestResourceStream("Behavioral.CalculationJournal")!;
        using var evaluator = new StreamReader(stream, Encoding.UTF8);
        var assertions = new BehavioralAssertionProjector().Project((await evaluator.ReadToEndAsync(Token)).Replace("\r\n", "\n", StringComparison.Ordinal));
        var baseline = prepared.GetProperty("baseline").Deserialize<D12CausalLeaseBaseline>(CandidatePreparationJson)!;
        var bindings = prepared.GetProperty("plans").EnumerateArray().Select(plan =>
        {
            var binding = plan.GetProperty("binding").Deserialize<D12CausalCommissionBinding>(CandidatePreparationJson)!;
            Assert.Equal(binding.Digest(), Field(plan, "bindingSha256"));
            Assert.Equal(BoundedHash(readbackPath), binding.HistoricalReadbackSha256);
            Assert.Equal(context.Digest(), binding.ContextSha256);
            Assert.Equal(assertions.ProjectionSha256, binding.AssertionProjectionSha256);
            var prompt = CausalInvestigationPrompt.Build(context, assertions, binding.CriterionId, []);
            var slot = Assert.Single(prior.Slots, s => s.CriterionId == binding.CriterionId);
            Assert.Equal(binding.Digest(), slot.BindingSha256);
            Assert.Equal(prompt.Digest(), slot.InitialPromptSha256);
            Assert.Equal(binding.SchemaSha256, prompt.SchemaSha256);
            Assert.Equal(binding.CatalogSha256, Field(prepared, "catalogSha256"));
            Assert.Equal(baseline.Project, binding.Project);
            Assert.Equal(baseline.LeaseSha256, binding.BaselineLeaseSha256);
            return binding;
        }).ToArray();
        Assert.Equal(7, bindings.Length);
        Assert.Equal(21, prior.MaximumRounds);
        Assert.Equal(prior.Slots.Select(s => s.CriterionId), bindings.Select(b => b.CriterionId));
        var cohort = prior with { Commit = commit };
        cohort.Validate();
        var entry = new D12CausalOwnerEntryBinding(cohort, orchestrationHash, reportHash, CanonicalJson.Hash(historical).Value);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var fixedRoot = D12CausalFixedDirectory(local, cohort.HistoricalLiveSha256);
        Assert.False(Path.Exists(fixedRoot), "Existing causal cohort root; no replay.");
        var catalog = new OllamaModelCatalog();
        var pinned = new Dictionary<string, string>(historical, StringComparer.OrdinalIgnoreCase);
        pinned.Add(orchestrationPath, orchestrationHash);
        pinned.Add(reportPath, reportHash);
        pinned.Add(preparationPath, prior.PreparationSha256);
        pinned.Add(promptPath, prior.PromptManifestSha256);
        if (live)
        {
            var acceptedPath = D11Required("CA_V8_D12_3_ENTRY_VALIDATION");
            var acceptedHash = BoundedHash(acceptedPath);
            var accepted = await ReadValidationAsync(acceptedPath, Token);
            Assert.Equal(commit, Field(accepted, "commit"));
            Assert.Equal("Passed", Field(accepted, "status"));
            Assert.Equal("V8_D12_CAUSAL_OWNER_ENTRY_PASS", Field(accepted, "marker"));
            Assert.All(accepted.GetProperty("stages").EnumerateArray(), stage =>
                Assert.Equal(0, stage.GetProperty("exitCode").GetInt32()));
            var previewPath = Field(accepted, "privateOwnerEntry");
            var previewHash = BoundedHash(previewPath);
            Assert.Equal(Field(accepted, "ownerEntrySha256"), previewHash);
            var preview = await ReadBoundedJsonAsync(previewPath, Token);
            Assert.Equal("AwaitingExactActualCausalAuthorization", Field(preview, "stage"));
            Assert.Equal(entry.Digest(), Field(preview, "entrySha256"));
            Assert.Equal(entry.Digest(), Field(accepted, "entryBindingSha256"));
            Assert.Equal(entry.Digest(), CanonicalJson.Hash(preview.GetProperty("entry")).Value);
            Assert.Equal(entry.Confirmation(), D11Required("CA_V8_D12_3_ENTRY_CONFIRMATION"));
            Assert.False(preview.GetProperty("authorizationConsumed").GetBoolean());
            Assert.False(preview.GetProperty("actualInferenceRequested").GetBoolean());
            pinned.Add(acceptedPath, acceptedHash);
            pinned.Add(previewPath, previewHash);
        }
        else
        {
            Assert.Null(Environment.GetEnvironmentVariable("CA_V8_D12_3_ENTRY_CONFIRMATION"));
            Assert.Null(Environment.GetEnvironmentVariable("CA_V8_D12_3_ENTRY_VALIDATION"));
        }

        async Task Current(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            foreach (var pair in pinned)
            {
                Assert.Equal(pair.Value, BoundedHash(pair.Key));
            }

            Assert.False(File.Exists(databasePath + "-wal") || File.Exists(databasePath + "-shm"));
            Assert.Equal(cohort.ServerVersion, await catalog.ReadAsync(cancellation));
            Assert.Equal(cohort.ModelDigest, await catalog.DigestAsync(cohort.Model, cancellation));
        }

        await Current(Token);
        var workspace = Path.GetDirectoryName(output)!;
        PrivateDataDirectory.Ensure(workspace);
        var isolated = Path.Combine(workspace, "entry-private-host");
        Assert.False(Path.Exists(isolated));
        PrivateDataDirectory.Ensure(isolated);
        var copy = Path.Combine(isolated, "codingassistant-v2.db");
        File.Copy(databasePath, copy);
        Assert.Equal(cohort.DatabaseSha256, BoundedHash(copy));
        // Background services never have an actual chat client. Only the
        // explicit cohort adapter may send a separately authorized request.
        using (var host = TestHost.Open(isolated, retainDataDirectory: true, qualificationServices: services =>
        {
            services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
        }))
        {
            var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            var reader = new D12CausalLeaseReader(contexts, baseline);
            reader.RequireCohortReferences([]);
            foreach (var binding in bindings)
            {
                reader.RequireBaseline(binding);
            }

            await using (var db = await contexts.CreateDbContextAsync(Token))
            {
                Assert.False(await db.Jobs.AnyAsync(j => j.State == JobState.Queued || j.State == JobState.Admitted ||
                    j.State == JobState.Running, Token));
                Assert.False(await db.LineageRepairAuthorizations.AnyAsync(Token));
                Assert.False(await db.DelegatedRepairAuthorizations.AnyAsync(Token));
                Assert.False(await db.NativePilotAttempts.AnyAsync(row => row.CleanupPending, Token));
            }

            await Current(Token);
            Assert.False(Path.Exists(fixedRoot));
            if (!live)
            {
                new BoundedCommissionLedger(workspace).WriteOnce(Path.GetFileName(output), new
                {
                    stage = "AwaitingExactActualCausalAuthorization",
                    entry,
                    entrySha256 = entry.Digest(),
                    confirmation = entry.Confirmation(),
                    maximumRounds = cohort.MaximumRounds,
                    fixedDirectory = fixedRoot,
                    authorizationConsumed = false,
                    actualInferenceRequested = false,
                    generatedSourceExecuted = false,
                    repairAuthorized = false,
                    executionEnabled = false,
                    runtimeQualified = false,
                    productAccepted = false,
                });
                return;
            }

            new BoundedCommissionLedger(workspace).WriteOnce("actual-entry-intent.json", new
            {
                entry,
                entrySha256 = entry.Digest(),
                isolatedDatabase = copy,
                fixedDirectory = fixedRoot,
                authorizationSha256 = Sha256Hex.Of(entry.Confirmation()).Value,
                generatedSourceExecuted = false,
                repairAuthorized = false,
                executionEnabled = false,
            });
            var intentPath = Path.Combine(workspace, "actual-entry-intent.json");
            var intentHash = BoundedHash(intentPath);
            pinned.Add(intentPath, intentHash);
            void RecordOwnerEntry(string root)
            {
                Assert.Equal(fixedRoot, root);
                new BoundedCommissionLedger(root).WriteOnce("owner-entry.json", new
                {
                    entry,
                    entrySha256 = entry.Digest(),
                    intentPath,
                    intentHash,
                    acceptedValidationSha256 = pinned[D11Required("CA_V8_D12_3_ENTRY_VALIDATION")],
                });
                var path = Path.Combine(root, "owner-entry.json");
                pinned.Add(path, BoundedHash(path));
            }

            var outcomes = await RunD12CausalCohortAsync(local, cohort, cohort.Confirmation(), bindings, context,
                assertions, reader, host.Services.GetRequiredService<InferenceGate>(),
                new D12CausalPinnedClientFactory(cohort), catalog, Current, Token, RecordOwnerEntry);
            await Current(Token);
            new BoundedCommissionLedger(workspace).WriteOnce(Path.GetFileName(output), new
            {
                stage = "AwaitingIndependentSemanticAdjudication",
                entry,
                entrySha256 = entry.Digest(),
                fixedDirectory = fixedRoot,
                isolatedDatabase = copy,
                outcomes,
                rounds = outcomes.Sum(o => o.Rounds),
                authorizationConsumed = true,
                actualInferenceRequested = true,
                generatedSourceExecuted = false,
                repairAuthorized = false,
                executionEnabled = false,
                runtimeQualified = false,
                productAccepted = false,
            });
        }
    }
}
