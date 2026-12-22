using System.Text;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Execution;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static async Task<T> ReadD12CausalCanonicalAsync<T>(string path, CancellationToken token) where T : class
    {
        var value = await ReadBoundedJsonAsync(path, token);
        var typed = value.Deserialize<T>(CandidatePreparationJson)!;
        Assert.Equal(BoundedHash(path), CanonicalJson.Hash(typed).Value);
        return typed;
    }

    private static Dictionary<string, string> D12CausalLedgerSnapshot(string root)
    {
        PrivateDataDirectory.Ensure(root);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFileSystemEntries(root).Order(StringComparer.Ordinal))
        {
            if (Directory.Exists(path))
            {
                PrivateDataDirectory.Ensure(path);
                foreach (var child in Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal))
                {
                    PrivateDataDirectory.ValidateFile(child);
                    Assert.False(Directory.Exists(child));
                    result.Add(Path.GetRelativePath(root, child), BoundedHash(child));
                }
            }
            else
            {
                PrivateDataDirectory.ValidateFile(path);
                result.Add(Path.GetRelativePath(root, path), BoundedHash(path));
            }
        }

        return result;
    }

    [Fact]
    public async Task D12_3_owner_actual_causal_readback()
    {
        var output = Environment.GetEnvironmentVariable("CA_V8_D12_3_READBACK_OUTPUT");
        if (string.IsNullOrEmpty(output))
        {
            Assert.Skip("Explicit owner-local evidence only.");
            return;
        }

        var actualPath = D11Required("CA_V8_D12_3_READBACK_ACTUAL");
        var actualHash = BoundedHash(actualPath);
        var actual = await ReadValidationAsync(actualPath, Token);
        const string actualCommit = "17b965ef4d8ee2f310633f203032d4b255ea5a2c";
        const string entryHash = "8e582b159e72b8400321e691a214e30a8ab9e4602d5f611958d0e465032bce3a";
        Assert.Equal(actualCommit, Field(actual, "commit"));
        Assert.Equal("V8_D12_ACTUAL_CAUSAL_REVIEW_REQUIRED", Field(actual, "marker"));
        Assert.Equal("Passed", Field(actual, "status"));
        Assert.Equal(entryHash, Field(actual, "entryBindingSha256"));
        Assert.True(actual.GetProperty("authorizationConsumed").GetBoolean());
        Assert.True(actual.GetProperty("actualInferenceRequested").GetBoolean());
        Assert.Equal(new[] { "format", "build", "actual-causal-cohort" },
            actual.GetProperty("stages").EnumerateArray().Select(s => Field(s, "name")));
        Assert.All(actual.GetProperty("stages").EnumerateArray(), s => Assert.Equal(0, s.GetProperty("exitCode").GetInt32()));

        var actualReportPath = Field(actual, "privateReport");
        var actualReportHash = BoundedHash(actualReportPath);
        Assert.Equal(Field(actual, "reportSha256"), actualReportHash);
        var actualReport = await ReadBoundedJsonAsync(actualReportPath, Token);
        Assert.Equal("AwaitingIndependentSemanticAdjudication", Field(actualReport, "stage"));
        Assert.Equal(entryHash, Field(actualReport, "entrySha256"));
        var entry = actualReport.GetProperty("entry").Deserialize<D12CausalOwnerEntryBinding>(CandidatePreparationJson)!;
        Assert.Equal(entryHash, entry.Digest());
        Assert.Equal(entryHash, CanonicalJson.Hash(actualReport.GetProperty("entry")).Value);
        var cohort = entry.Cohort;
        cohort.Validate();
        Assert.Equal(actualCommit, cohort.Commit);
        Assert.Equal(7, cohort.Slots.Length);
        Assert.Equal(21, cohort.MaximumRounds);
        var root = D12CausalFixedDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            cohort.HistoricalLiveSha256);
        Assert.Equal(root, Field(actual, "fixedDirectory"));
        Assert.Equal(root, Field(actualReport, "fixedDirectory"));
        Assert.True(Directory.Exists(root));

        var acceptedPath = Field(actual, "acceptedValidation");
        var acceptedHash = BoundedHash(acceptedPath);
        Assert.Equal(Field(actual, "acceptedValidationSha256"), acceptedHash);
        var accepted = await ReadValidationAsync(acceptedPath, Token);
        Assert.Equal(actualCommit, Field(accepted, "commit"));
        Assert.Equal("Passed", Field(accepted, "status"));
        Assert.Equal("V8_D12_CAUSAL_OWNER_ENTRY_PASS", Field(accepted, "marker"));
        Assert.Equal(entryHash, Field(accepted, "entryBindingSha256"));
        var previewPath = Field(accepted, "privateOwnerEntry");
        var previewHash = BoundedHash(previewPath);
        Assert.Equal(Field(accepted, "ownerEntrySha256"), previewHash);
        var preview = await ReadBoundedJsonAsync(previewPath, Token);
        Assert.Equal("AwaitingExactActualCausalAuthorization", Field(preview, "stage"));
        Assert.Equal(entryHash, CanonicalJson.Hash(preview.GetProperty("entry")).Value);
        Assert.Equal(entry.Confirmation(), Field(preview, "confirmation"));
        Assert.False(preview.GetProperty("authorizationConsumed").GetBoolean());
        Assert.False(preview.GetProperty("actualInferenceRequested").GetBoolean());
        foreach (var document in new[] { actual, actualReport, accepted, preview })
        {
            foreach (var flag in new[] { "generatedSourceExecuted", "repairAuthorized", "executionEnabled", "runtimeQualified", "productAccepted" })
            {
                Assert.False(document.GetProperty(flag).GetBoolean());
            }
        }

        var orchestrationPath = Field(accepted, "acceptedOrchestration");
        Assert.Equal(entry.OrchestrationValidationSha256, BoundedHash(orchestrationPath));
        var orchestration = await ReadValidationAsync(orchestrationPath, Token);
        Assert.Equal("fa66b7d407ed989551e1652861c23614201b00c2", Field(orchestration, "commit"));
        Assert.Equal("Passed", Field(orchestration, "status"));
        Assert.Equal("V8_D12_CAUSAL_COHORT_ORCHESTRATION_PASS", Field(orchestration, "marker"));
        var reportPath = Field(orchestration, "privateCohortPreflight");
        Assert.Equal(entry.OrchestrationReportSha256, BoundedHash(reportPath));
        var previous = await ReadBoundedJsonAsync(reportPath, Token);
        var previousCohort = previous.GetProperty("binding").Deserialize<D12CausalCohortBinding>(CandidatePreparationJson)!;
        Assert.Equal(cohort.Digest(), (previousCohort with { Commit = actualCommit }).Digest());
        var historical = orchestration.GetProperty("retainedHashes").EnumerateObject().ToDictionary(
            p => p.Name, p => p.Value.GetString()!, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(entry.HistoricalInputsSha256, CanonicalJson.Hash(historical).Value);
        var pinned = new Dictionary<string, string>(historical, StringComparer.OrdinalIgnoreCase)
        {
            [actualPath] = actualHash,
            [actualReportPath] = actualReportHash,
            [acceptedPath] = acceptedHash,
            [previewPath] = previewHash,
            [orchestrationPath] = entry.OrchestrationValidationSha256,
            [reportPath] = entry.OrchestrationReportSha256,
        };
        var preparationPath = Field(orchestration, "privatePreparation");
        var promptPath = Field(orchestration, "privatePromptManifest");
        pinned.Add(preparationPath, cohort.PreparationSha256);
        pinned.Add(promptPath, cohort.PromptManifestSha256);
        var prepared = await ReadBoundedJsonAsync(preparationPath, Token);
        var promptManifest = await ReadBoundedJsonAsync(promptPath, Token);
        Assert.Equal(cohort.PreparationSha256, Field(promptManifest, "preparationSha256"));
        var packetPath = Assert.Single(historical, p => p.Value == Field(prepared, "historicalPacketSha256")).Key;
        var packet = await ReadBoundedJsonAsync(packetPath, Token);
        Assert.Equal(cohort.HistoricalLiveSha256, Field(packet, "liveSha256"));
        Assert.Equal(cohort.DatabaseSha256, Field(packet, "actualDatabaseSha256"));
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
            Assert.Equal(binding.Digest(), CanonicalJson.Hash(plan.GetProperty("binding")).Value);
            return binding;
        }).ToArray();
        Assert.Equal(cohort.Slots.Select(s => s.CriterionId), bindings.Select(b => b.CriterionId));
        var snapshot = D12CausalLedgerSnapshot(root);
        var claimPath = Path.Combine(root, "cohort.claim");
        Assert.Equal(cohort.Digest(), BoundedHash(claimPath));
        var ownerEntry = await ReadBoundedJsonAsync(Path.Combine(root, "owner-entry.json"), Token);
        Assert.Equal(entryHash, Field(ownerEntry, "entrySha256"));
        Assert.Equal(entryHash, CanonicalJson.Hash(ownerEntry.GetProperty("entry")).Value);
        Assert.Equal(acceptedHash, Field(ownerEntry, "acceptedValidationSha256"));
        var intentPath = Field(ownerEntry, "intentPath");
        Assert.Equal(Path.Combine(Path.GetDirectoryName(actualReportPath)!, "actual-entry-intent.json"), intentPath);
        pinned.Add(intentPath, Field(ownerEntry, "intentHash"));
        var intent = await ReadBoundedJsonAsync(intentPath, Token);
        Assert.Equal(entryHash, CanonicalJson.Hash(intent.GetProperty("entry")).Value);
        Assert.Equal(entryHash, Field(intent, "entrySha256"));
        Assert.Equal(Sha256Hex.Of(entry.Confirmation()).Value, Field(intent, "authorizationSha256"));
        var database = Field(actualReport, "isolatedDatabase");
        Assert.Equal(Path.Combine(Path.GetDirectoryName(actualReportPath)!, "entry-private-host", "codingassistant-v2.db"), database);
        Assert.Equal(database, Field(intent, "isolatedDatabase"));
        Assert.Equal(root, Field(intent, "fixedDirectory"));
        Assert.False(File.Exists(database + "-wal") || File.Exists(database + "-shm"));
        var databaseHash = BoundedHash(database);
        pinned.Add(database, databaseHash);
        var terminal = await ReadBoundedJsonAsync(Path.Combine(root, "cohort.terminal.json"), Token);
        Assert.Equal(cohort.Digest(), Field(terminal, "bindingSha256"));
        Assert.Equal("AwaitingIndependentSemanticAdjudication", Field(terminal, "status"));
        Assert.Equal(CanonicalJson.Hash(actualReport.GetProperty("outcomes")), CanonicalJson.Hash(terminal.GetProperty("outcomes")));
        Assert.False(terminal.GetProperty("semanticSufficiencyEstablished").GetBoolean());
        Assert.False(terminal.GetProperty("repairAuthorized").GetBoolean());
        Assert.False(terminal.GetProperty("executionEnabled").GetBoolean());
        Assert.Equal(actualReport.GetProperty("rounds").GetInt32(), terminal.GetProperty("rounds").GetInt32());
        Assert.All(pinned, pair => Assert.Equal(pair.Value, BoundedHash(pair.Key)));

        var workspace = Path.GetDirectoryName(output)!;
        PrivateDataDirectory.Ensure(workspace);
        var isolated = Path.Combine(workspace, "readback-private-host");
        Assert.False(Path.Exists(isolated));
        PrivateDataDirectory.Ensure(isolated);
        var copy = Path.Combine(isolated, "codingassistant-v2.db");
        File.Copy(database, copy);
        Assert.Equal(databaseHash, BoundedHash(copy));
        var references = new HashSet<string>(StringComparer.Ordinal);
        var leases = new HashSet<string>(StringComparer.Ordinal);
        var expectedFiles = new HashSet<string>(StringComparer.Ordinal) { "cohort.claim", "owner-entry.json", "cohort.terminal.json" };
        var criteria = new List<object>();
        var ready = 0;
        using (var host = TestHost.Open(isolated, retainDataDirectory: true, qualificationServices: services =>
        {
            services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
        }))
        {
            var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            var reader = new D12CausalLeaseReader(contexts, baseline);
            foreach (var binding in bindings)
            {
                var slot = Assert.Single(cohort.Slots, s => s.CriterionId == binding.CriterionId);
                Assert.Equal(binding.Digest(), slot.BindingSha256);
                var relative = Sha256Hex.Of(binding.CriterionId).Value;
                var directory = Path.Combine(root, relative);
                var commission = new D12CausalCommission(binding, context, assertions, new BoundedCommissionLedger(directory));
                var read = commission.ReadPersistent(reader);
                Assert.Null(read.NextAssignment);
                Assert.Contains(read.Status, new[] { "AwaitingIndependentSemanticReview", "ExhaustedUnresolved" });
                var outcome = Assert.Single(actualReport.GetProperty("outcomes").EnumerateArray(), o => Field(o, "criterionId") == binding.CriterionId);
                Assert.Equal(binding.Digest(), Field(outcome, "bindingSha256"));
                Assert.Equal(read.Digest(), Field(outcome, "readbackSha256"));
                Assert.Equal(read.Status, Field(outcome, "status"));
                Assert.Equal(read.Rounds.Count, outcome.GetProperty("rounds").GetInt32());
                Assert.InRange(read.Rounds.Count, 1, 3);
                expectedFiles.Add(Path.Combine(relative, "causal.claim"));
                Assert.Equal(binding.Digest(), snapshot[Path.Combine(relative, "causal.claim")]);
                var retained = new List<CausalRetainedRound>();
                var rounds = new List<object>();
                foreach (var round in read.Rounds)
                {
                    var admissionName = Path.Combine(relative, $"round-{round.Round}.admission.json");
                    var receiptName = Path.Combine(relative, $"round-{round.Round}.receipt.json");
                    expectedFiles.Add(admissionName);
                    expectedFiles.Add(receiptName);
                    var admission = await ReadD12CausalCanonicalAsync<D12CausalAdmission>(Path.Combine(root, admissionName), Token);
                    var receipt = await ReadD12CausalCanonicalAsync<D12CausalReceipt>(Path.Combine(root, receiptName), Token);
                    var prompt = CausalInvestigationPrompt.Build(context, assertions, binding.CriterionId, retained);
                    Assert.Equal(prompt.Digest(), admission.PromptSha256);
                    Assert.Equal(round.AssignmentSha256, admission.AssignmentSha256);
                    Assert.Equal(binding.Digest(), admission.BindingSha256);
                    Assert.Equal(admission, receipt.Admission);
                    Assert.Equal(binding.Digest(), receipt.BindingSha256);
                    Assert.Equal(round.ReceiptSha256, snapshot[receiptName]);
                    Assert.Equal(round.ResponseSha256, receipt.Reply.ResponseSha256);
                    Assert.Equal(round.ResponseSha256, Sha256Hex.Of(receipt.Reply.Text).Value);
                    Assert.True(references.Add(admission.ReferenceId));
                    Assert.True(leases.Add(receipt.Reply.LeaseId));
                    if (round.Round == 1)
                    {
                        Assert.Equal(slot.InitialPromptSha256, prompt.Digest());
                    }

                    var assignment = CausalInvestigationProtocol.ReconstructAssignment(context, assertions, binding.CriterionId, round.Round);
                    var selection = CausalInvestigationProtocol.Parse(assignment, round.ReceiptSha256, receipt.Reply.Text);
                    Assert.Equal(CanonicalJson.Hash(round.Check), CanonicalJson.Hash(CausalInvestigationProtocol.Check(assignment, selection)));
                    retained.Add(new(round.AssignmentSha256, round.ReceiptSha256, round.ResponseSha256, receipt.Reply.Text));
                    rounds.Add(new { round.Round, admission, receipt.Reply, assignment, selection, round.Check, round.ReceiptSha256 });
                }

                if (read.Status == "AwaitingIndependentSemanticReview")
                {
                    ready++;
                }

                criteria.Add(new { binding.CriterionId, read.Status, read.Observations, rounds, readbackSha256 = read.Digest() });
            }

            reader.RequireCohortReferences(references);
        }

        Assert.Equal(actualReport.GetProperty("rounds").GetInt32(), references.Count);
        Assert.Equal(references.Count, leases.Count);
        Assert.True(expectedFiles.SetEquals(snapshot.Keys));
        Assert.Equal(CanonicalJson.Hash(snapshot), CanonicalJson.Hash(D12CausalLedgerSnapshot(root)));
        Assert.All(pinned, pair => Assert.Equal(pair.Value, BoundedHash(pair.Key)));
        new BoundedCommissionLedger(workspace).WriteOnce(Path.GetFileName(output), new
        {
            stage = "AwaitingIndependentSemanticAdjudication",
            entrySha256 = entryHash,
            actualValidationSha256 = actualHash,
            actualReportSha256 = actualReportHash,
            actualDatabaseSha256 = databaseHash,
            ledgerSha256 = CanonicalJson.Hash(snapshot).Value,
            context,
            assertions,
            criteria,
            acceptedRounds = references.Count,
            selectionCompleteCriteria = ready,
            exhaustedCriteria = bindings.Length - ready,
            semanticSufficiencyEstablished = false,
            newActualInferenceRequested = false,
            generatedSourceExecuted = false,
            repairAuthorized = false,
            executionEnabled = false,
            runtimeQualified = false,
            productAccepted = false,
        });
    }
}
