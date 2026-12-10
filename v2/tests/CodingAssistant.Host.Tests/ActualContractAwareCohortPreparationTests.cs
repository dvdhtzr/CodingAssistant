using System.Text.Json;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    [Fact]
    public async Task Actual_contract_aware_cohort_preparation_is_read_only()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_D6_PREPARE") != "1")
        {
            Assert.Skip("Explicit owner-local D6 metadata and historical readback only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing D6 preparation input: " + key);
        var commit = Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        var report = Path.GetFullPath(Required("CA_V8_REPORT"));
        var workspace = Path.GetDirectoryName(report)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        var draft = Path.GetFullPath(Required("CA_V8_BOUNDED_DRAFT"));
        var repair = Path.GetFullPath(Required("CA_V8_BOUNDED_REPAIR"));
        var d5 = Path.GetFullPath(Required("CA_V8_D5_EVIDENCE"));
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var oldLedger = Path.Combine(local, "CodingAssistant-V8-BoundedCohort", BoundedDraftHash);
        var newLedger = Path.Combine(local, "CodingAssistant-V8-ContractAwareCohort", ContractAwareDraftId);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        var token = deadline.Token;
        var facts = new Dictionary<string, object?>
        {
            ["commit"] = commit,
            ["version"] = ContractAwareVersion,
            ["stage"] = "ReadD5Acceptance",
            ["passed"] = false,
            ["historicalEvidenceReadbackPassed"] = false,
            ["contractReviewPassed"] = false,
            ["cohortCommissioned"] = false,
            ["actualInferenceRequested"] = false,
            ["generatedSourceExecuted"] = false,
            ["executionEnabled"] = false,
            ["coverageApproved"] = false,
            ["runtimeQualified"] = false,
            ["productAccepted"] = false,
            ["generationAdmissionEnabled"] = false,
        };
        async Task SaveAsync()
        {
            await File.WriteAllTextAsync(report + ".tmp", JsonSerializer.Serialize(facts, CandidatePreparationJson), CancellationToken.None);
            File.Move(report + ".tmp", report, overwrite: true);
            PrivateDataDirectory.ValidateFile(report);
        }

        void RequireUnusedD6()
        {
            Assert.False(Directory.Exists(newLedger) && Directory.EnumerateFileSystemEntries(newLedger).Any(),
                "A D6 ledger already exists; preserve it and refuse a new preparation.");
        }

        try
        {
            await SaveAsync();
            RequireUnusedD6();
            var d5Hash = BoundedHash(d5);
            PrivateDataDirectory.ValidateFile(d5);
            Assert.InRange(new FileInfo(d5).Length, 1L, 2097152L);
            // Windows PowerShell 5.1 writes a UTF-8 BOM; decode text before parsing JSON.
            using (var acceptance = JsonDocument.Parse(await File.ReadAllTextAsync(d5, token)))
            {
                _ = CanonicalJson.Canonicalize(acceptance.RootElement);
                RequireD5Acceptance(acceptance.RootElement);
            }

            facts["stage"] = "ReconstructD4Binding";
            await SaveAsync();
            // Reconstruct the historical binding at ITS commit, never create a fresh D4 claim.
            var (prior, pins, receipts) = await CaptureBoundedCommissionAsync(workspace, D4FailedCommit, draft, repair, token);
            Assert.Equal(FailedBoundedBinding, prior.Digest());
            facts["stage"] = "ReadD4LedgerAndSource";
            await SaveAsync();
            var ledgerHash = await ReadFailedBoundedLedgerAsync(oldLedger, prior, pins, token);
            facts["historicalEvidenceReadbackPassed"] = true;
            facts["stage"] = "PinIndependentEvaluator";
            await SaveAsync();
            var original = (await ReadBoundedJsonAsync(Path.Combine(OriginalWorkspace, "positive.review.json"), token))
                .Deserialize<ActualCandidateReviewPackage>(CandidatePreparationJson)!;
            Assert.Equal(CanonicalJson.Hash(original.BinderPins), CanonicalJson.Hash(pins));
            Assert.Equal(original.HistoricalReceiptNames, receipts);
            // The 43-file frozen evaluator closure is still the original one. The launch bridge
            // was separately revised before D4; bind its current D4 bytes, not the obsolete
            // original package's launch hash. The launcher verifies no tools changed since D4.
            var launchBridgeHash = BoundedHash(Path.Combine(pins.RepositoryRoot, NativeQualificationLaunchPins.ScriptPath));
            // No Docker or Ollama process is started.
            void RequirePins()
            {
                RequireBoundedPins(prior, pins);
                EvaluationBinderPins.RequireFile(pins.DockerExecutable, pins.DockerSha256);
                EvaluationBinderPins.RequireClosure(pins.RepositoryRoot, pins.ModulePins, EvaluationBinderPins.PilotFiles);

                EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, PilotInspectorBinding.InspectorPath),
                    Field(original.AdditionalPins, "inspector"));
                EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, PilotInspectorBinding.BridgePath),
                    Field(original.AdditionalPins, "transportBridge"));
                EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, NativeQualificationLaunchPins.ScriptPath),
                    launchBridgeHash);
                foreach (var entry in original.AdditionalPins.GetProperty("cleanup").EnumerateObject())
                {
                    EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, entry.Name), entry.Value.GetString()!);
                }
            }

            RequirePins();
            var binderHash = CanonicalJson.Hash(new { Pins = pins, original.AdditionalPins, CurrentLaunchBridgeSha256 = launchBridgeHash, Receipts = receipts }).Value;
            facts["currentLaunchBridgeSha256"] = launchBridgeHash;
            facts["stage"] = "ReviewFreshPlanBlueprints";
            await SaveAsync();
            var binding = CreateContractAwareBinding(commit, prior, ledgerHash, binderHash, d5Hash);
            var bindingElement = JsonSerializer.SerializeToElement(binding, CandidatePreparationJson);
            RequireExactContractAwareReview(binding, bindingElement, binding.Digest());
            Assert.DoesNotContain(binding.Scenarios, scenario =>
                scenario.RequestId == prior.PositiveRequestId || scenario.RequestId == prior.NegativeRequestId);
            facts["binding"] = binding;
            facts["bindingSha256"] = binding.Digest();
            facts["contractReviewPassed"] = true;
            // Re-read all historical pins, D5 evidence and D4 failed source after preparation.
            Assert.Equal(prior.HistoricalEvidenceSha256, await CaptureBoundedHistoryAsync(workspace, D4FailedCommit, repair, token));
            Assert.Equal(ledgerHash, await ReadFailedBoundedLedgerAsync(oldLedger, prior, pins, token));
            Assert.Equal(d5Hash, BoundedHash(d5));
            Assert.Equal(prior.DraftFileSha256, BoundedHash(draft));
            Assert.Equal(prior.RepairReportSha256, BoundedHash(repair));
            RequirePins();
            RequireUnusedD6();
            facts["stage"] = "AwaitingCommissioningAdapterReview";
            facts["passed"] = true;
        }
        catch (Exception error)
        {
            facts["failureType"] = error.GetType().FullName;
            facts["failureMessage"] = error.Message;
            throw;
        }
        finally
        {
            await SaveAsync();
        }
    }
}
