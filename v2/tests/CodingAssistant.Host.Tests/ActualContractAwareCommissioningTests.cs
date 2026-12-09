using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static readonly string[] D7ValidationStages = ["format", "build", "contract-aware-preparation",
        "contract-aware-commissioning", "backend", "ef", "owner-read-only-commissioning-preparation"];
    private static readonly string[] D9ValidationStages = ["format", "build", "contract-aware-preparation",
        "contract-aware-commissioning", "environmental-successor", "backend", "ef", "owner-read-only-successor-preparation"];

    private static void RequireModelFreeValidation(JsonElement validation, string commit, string marker, string[] stages)
    {
        Assert.Equal(commit, Field(validation, "commit"));
        Assert.Equal("feature/v8-actual-candidate-qualification", Field(validation, "branch"));
        Assert.Equal("Passed", Field(validation, "status"));
        Assert.Equal(marker, Field(validation, "marker"));
        Assert.Equal("ModelFree", Field(validation, "mode"));
        foreach (var flag in new[] { "actualInferenceRequested", "cohortCommissioned", "generatedSourceExecuted",
            "executionEnabled", "schemaChange", "runtimeQualified", "productAccepted" })
        {
            Assert.False(validation.GetProperty(flag).GetBoolean());
        }

        var results = validation.GetProperty("stages").EnumerateArray().ToArray();
        Assert.Equal(stages, results.Select(stage => Field(stage, "name")));
        Assert.All(results, stage => Assert.Equal(0, stage.GetProperty("exitCode").GetInt32()));
    }

    private static void RequirePrivatePreparation(JsonElement report, string commit, string version, string stage)
    {
        Assert.Equal(commit, Field(report, "commit"));
        Assert.Equal(version, Field(report, "version"));
        Assert.Equal(stage, Field(report, "stage"));
        Assert.True(report.GetProperty("passed").GetBoolean());
        Assert.True(report.GetProperty("historicalEvidenceReadbackPassed").GetBoolean());
        Assert.True(report.GetProperty("contractReviewPassed").GetBoolean());
        foreach (var flag in new[] { "cohortCommissioned", "actualInferenceRequested", "generatedSourceExecuted",
            "executionEnabled", "coverageApproved", "runtimeQualified", "productAccepted", "generationAdmissionEnabled" })
        {
            Assert.False(report.GetProperty(flag).GetBoolean());
        }
    }

    private static async Task<JsonElement> ReadValidationAsync(string path, CancellationToken cancellation)
    {
        PrivateDataDirectory.ValidateFile(path);
        Assert.InRange(new FileInfo(path).Length, 1L, 2097152L);
        // Owner PowerShell 5.1 evidence contains a UTF-8 BOM.
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path, cancellation));
        _ = CanonicalJson.Canonicalize(document.RootElement);
        return document.RootElement.Clone();
    }

    private static void RequireD7Pins(BoundedCommissionBinding prior, NativeEvaluationBinderPins pins,
        ActualCandidateReviewPackage original, string launchBridgeHash)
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

    private static async Task<(D7CommissionBinding Binding, BoundedCommissionBinding Prior, NativeEvaluationBinderPins Pins,
        string[] Receipts, ActualCandidateReviewPackage Original, string LaunchBridgeHash)> ReconstructD7BindingAsync(
        string workspace, string commit, string draft, string repair, string d5, string d6Validation, string d6Review,
        CancellationToken token)
    {
        var validationHash = BoundedHash(d6Validation);
        var reviewHash = BoundedHash(d6Review);
        var d5Hash = BoundedHash(d5);
        var validation = await ReadValidationAsync(d6Validation, token);
        RequireModelFreeValidation(validation, D6ValidatedCommit, "V8_CONTRACT_AWARE_PREPARATION_PASS",
            ["format", "build", "contract-aware-preparation", "backend", "ef", "owner-read-only-preparation"]);
        Assert.Equal(Path.GetFullPath(Field(validation, "privateReview")), Path.GetFullPath(d6Review));
        var report = await ReadBoundedJsonAsync(d6Review, token);
        RequirePrivatePreparation(report, D6ValidatedCommit, ContractAwareVersion, "AwaitingCommissioningAdapterReview");
        RequireD5Acceptance(await ReadValidationAsync(d5, token));

        // Reconstruct the consumed D4 authority at its historical commit and then the D6
        // preparation at its accepted commit, never by trusting supplied plan hashes.
        var (prior, pins, receipts) = await CaptureBoundedCommissionAsync(workspace, D4FailedCommit, draft, repair, token);
        Assert.Equal(FailedBoundedBinding, prior.Digest());
        var oldLedger = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant-V8-BoundedCohort", BoundedDraftHash);
        var oldLedgerHash = await ReadFailedBoundedLedgerAsync(oldLedger, prior, pins, token);
        var original = (await ReadBoundedJsonAsync(Path.Combine(OriginalWorkspace, "positive.review.json"), token))
            .Deserialize<ActualCandidateReviewPackage>(CandidatePreparationJson)!;
        Assert.Equal(CanonicalJson.Hash(original.BinderPins), CanonicalJson.Hash(pins));
        Assert.Equal(original.HistoricalReceiptNames, receipts);
        var launchBridgeHash = BoundedHash(Path.Combine(pins.RepositoryRoot, NativeQualificationLaunchPins.ScriptPath));
        Assert.Equal(Field(report, "currentLaunchBridgeSha256"), launchBridgeHash);
        RequireD7Pins(prior, pins, original, launchBridgeHash);
        var binderHash = CanonicalJson.Hash(new
        {
            Pins = pins,
            original.AdditionalPins,
            CurrentLaunchBridgeSha256 = launchBridgeHash,
            Receipts = receipts,
        }).Value;
        var preparation = CreateContractAwareBinding(D6ValidatedCommit, prior, oldLedgerHash, binderHash, d5Hash);
        RequireExactContractAwareReview(preparation, report.GetProperty("binding"), Field(report, "bindingSha256"));
        Assert.Equal(preparation.Digest(), Field(validation, "bindingSha256"));
        Assert.Equal(validationHash, BoundedHash(d6Validation));
        Assert.Equal(reviewHash, BoundedHash(d6Review));
        Assert.Equal(d5Hash, BoundedHash(d5));
        Assert.Equal(prior.DraftFileSha256, BoundedHash(draft));
        Assert.Equal(prior.RepairReportSha256, BoundedHash(repair));
        return (new D7CommissionBinding(D7Version, commit, preparation, reviewHash, validationHash),
            prior, pins, receipts, original, launchBridgeHash);
    }

    [Fact]
    public async Task Actual_contract_aware_commissioning_preparation_or_commission()
    {
        var d7 = Environment.GetEnvironmentVariable("CA_V8_D7_ADAPTER") == "1";
        var d9 = Environment.GetEnvironmentVariable("CA_V8_D9_ADAPTER") == "1";
        if (!d7 && !d9)
        {
            Assert.Skip("Explicit owner-local commissioning adapter; no inference in the model-free suite.");
            return;
        }

        Assert.False(d7 && d9, "D7 and D9 opt-ins are mutually exclusive.");

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing D7 input: " + key);
        var phase = Required(d9 ? "CA_V8_D9_PHASE" : "CA_V8_D7_PHASE");
        Assert.Contains(phase, new[] { "Prepare", "Commission" });
        var commit = Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        var report = Path.GetFullPath(Required("CA_V8_REPORT"));
        var workspace = Path.GetDirectoryName(report)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        var draft = Path.GetFullPath(Required("CA_V8_BOUNDED_DRAFT"));
        var repair = Path.GetFullPath(Required("CA_V8_BOUNDED_REPAIR"));
        var d5 = Path.GetFullPath(Required("CA_V8_D5_EVIDENCE"));
        var d6Validation = Path.GetFullPath(Required("CA_V8_D6_EVIDENCE"));
        var d6Review = Path.GetFullPath(Required("CA_V8_D6_REVIEW"));
        var priorLedgerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant-V8-ContractAwareCohort", ContractAwareDraftId);
        var ledgerPath = d9 ? D9LedgerPath(priorLedgerPath) : priorLedgerPath;
        var failurePath = d9 ? Path.GetFullPath(Required("CA_V8_D8_REPORT")) : string.Empty;
        var d7ValidationPath = d9 ? Path.GetFullPath(Required("CA_V8_D7_EVIDENCE")) : string.Empty;
        var d7PreviewPath = d9 ? Path.GetFullPath(Required("CA_V8_D7_PREVIEW")) : string.Empty;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(phase == "Prepare" ? TimeSpan.FromMinutes(10) : TimeSpan.FromMinutes(90));
        var token = deadline.Token;
        var facts = new Dictionary<string, object?>
        {
            ["commit"] = commit,
            ["version"] = d9 ? D9Version : D7Version,
            ["phase"] = phase,
            ["stage"] = "HistoricalRecapture",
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
            ["environmentalPreflightPassed"] = false,
            ["zeroPriorAdmissionsReadbackPassed"] = false,
        };
        async Task SaveAsync()
        {
            await File.WriteAllTextAsync(report + ".tmp", JsonSerializer.Serialize(facts, CandidatePreparationJson), CancellationToken.None);
            File.Move(report + ".tmp", report, overwrite: true);
            PrivateDataDirectory.ValidateFile(report);
        }

        try
        {
            await SaveAsync();
            Assert.False(Directory.Exists(ledgerPath) && Directory.EnumerateFileSystemEntries(ledgerPath).Any(),
                "Commissioning authority already consumed; no replay or restart continuation.");
            var (originalBinding, prior, pins, receipts, original, launchBridgeHash) = await ReconstructD7BindingAsync(
                workspace, d9 ? D8Commit : commit, draft, repair, d5, d6Validation, d6Review, token);
            var successor = d9 ? await ReconstructD9Async(commit, originalBinding, priorLedgerPath, failurePath,
                d7ValidationPath, d7PreviewPath, token) : null;
            var binding = successor?.Effective() ?? originalBinding;
            var authorityDigest = successor?.Digest() ?? binding.Digest();
            var confirmation = successor?.Confirmation() ?? binding.Confirmation();
            if (successor is not null)
            {
                facts["zeroPriorAdmissionsReadbackPassed"] = true;
                facts["zeroPriorEvidence"] = successor.ZeroEvidence;
            }
            void RequirePins() => RequireD7Pins(prior, pins, original, launchBridgeHash);
            async Task RequireHistoricalInputsAsync()
            {
                Assert.Equal(prior.HistoricalEvidenceSha256, await CaptureBoundedHistoryAsync(workspace, D4FailedCommit, repair, token));
                var oldLedger = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CodingAssistant-V8-BoundedCohort", BoundedDraftHash);
                Assert.Equal(binding.Preparation.PriorLedgerSha256, await ReadFailedBoundedLedgerAsync(oldLedger, prior, pins, token));
                Assert.Equal(binding.Preparation.D5EvidenceSha256, BoundedHash(d5));
                Assert.Equal(binding.PreparationReportSha256, BoundedHash(d6Review));
                Assert.Equal(binding.PreparationValidationSha256, BoundedHash(d6Validation));
                Assert.Equal(prior.DraftFileSha256, BoundedHash(draft));
                Assert.Equal(prior.RepairReportSha256, BoundedHash(repair));
                RequirePins();
                if (successor is not null)
                {
                    await RequireD9HistoricalFilesAsync(successor, priorLedgerPath, failurePath, d7ValidationPath, d7PreviewPath, token);
                }
            }

            facts["binding"] = successor is null ? (object)binding : successor;
            facts["bindingSha256"] = authorityDigest;
            facts["confirmation"] = confirmation;
            facts["historicalEvidenceReadbackPassed"] = true;
            facts["contractReviewPassed"] = true;
            await RequireHistoricalInputsAsync();
            var defaults = new ModelDefaults();
            var catalog = new OllamaModelCatalog();
            var model = Field(binding.Preparation.ModelPins, "coder");
            var digest = Field(binding.Preparation.ModelPins, "coderDigest");
            var qa = Field(binding.Preparation.ModelPins, "qa");
            var qaDigest = Field(binding.Preparation.ModelPins, "qaDigest");
            var server = Field(binding.Preparation.ModelPins, "serverVersion");
            async Task RequireModelsAsync()
            {
                // Metadata-only GETs against the fixed loopback catalog; no chat client,
                // generation endpoint, model load, job dispatch or host mutation.
                Assert.Equal(server, await catalog.ReadAsync(token));
                Assert.Equal(model, defaults.Coder);
                Assert.Equal(qa, defaults.Qa);
                Assert.Equal(Field(binding.Preparation.ModelPins, "reviewer"), defaults.Reviewer);
                Assert.Equal(digest, await catalog.DigestAsync(model, token));
                Assert.Equal(qaDigest, await catalog.DigestAsync(qa, token));
                Assert.Equal(Field(binding.Preparation.ModelPins, "reviewerDigest"), await catalog.DigestAsync(defaults.Reviewer, token));
                Assert.Equal(server, await catalog.ReadAsync(token));
            }

            async Task PreflightAsync()
            {
                await RequireHistoricalInputsAsync();
                if (successor is not null)
                {
                    var recaptured = await ReadD9ZeroAsync(successor.Prior, token);
                    Assert.Equal(CanonicalJson.Hash(successor.ZeroEvidence), CanonicalJson.Hash(recaptured));
                }

                await RequireModelsAsync();
            }

            facts["stage"] = "EnvironmentalPreflight";
            await SaveAsync();
            await PreflightAsync();
            facts["environmentalPreflightPassed"] = true;
            if (phase == "Prepare")
            {
                Assert.False(Directory.Exists(ledgerPath) && Directory.EnumerateFileSystemEntries(ledgerPath).Any());
                facts["stage"] = d9 ? "AwaitingExactD9SuccessorCommissioningAuthorization" : "AwaitingExactD7CommissioningAuthorization";
                facts["passed"] = true;
                return;
            }

            // Preparation is not authorization. D9 never reuses the consumed D8
            // confirmation; its own model-free validation, preview, exact confirmation
            // and freshly repeated environmental readback must precede the durable claim.
            var validationPath = Path.GetFullPath(Required(d9 ? "CA_V8_D9_EVIDENCE" : "CA_V8_D7_EVIDENCE"));
            var previewPath = Path.GetFullPath(Required(d9 ? "CA_V8_D9_PREVIEW" : "CA_V8_D7_PREVIEW"));
            var validationHash = BoundedHash(validationPath);
            var previewHash = BoundedHash(previewPath);
            var validation = await ReadValidationAsync(validationPath, token);
            RequireModelFreeValidation(validation, commit,
                d9 ? "V8_ENVIRONMENTAL_SUCCESSOR_PASS" : "V8_CONTRACT_AWARE_COMMISSIONING_PASS",
                d9 ? D9ValidationStages : D7ValidationStages);
            Assert.Equal(Path.GetFullPath(Field(validation, "privateReview")), previewPath);
            Assert.Equal(authorityDigest, Field(validation, "bindingSha256"));
            var preview = await ReadBoundedJsonAsync(previewPath, token);
            RequirePrivatePreparation(preview, commit, d9 ? D9Version : D7Version,
                d9 ? "AwaitingExactD9SuccessorCommissioningAuthorization" : "AwaitingExactD7CommissioningAuthorization");
            Assert.Equal("Prepare", Field(preview, "phase"));
            Assert.Equal(authorityDigest, Field(preview, "bindingSha256"));
            Assert.Equal(confirmation, Field(preview, "confirmation"));
            var suppliedConfirmation = Required(d9 ? "CA_V8_D9_CONFIRMATION" : "CA_V8_D7_CONFIRMATION");
            Assert.Equal(confirmation, suppliedConfirmation);
            Assert.True(preview.GetProperty("environmentalPreflightPassed").GetBoolean());
            if (d9)
            {
                Assert.True(preview.GetProperty("zeroPriorAdmissionsReadbackPassed").GetBoolean());
            }

            async Task FinalPreflightAsync()
            {
                Assert.Equal(validationHash, BoundedHash(validationPath));
                Assert.Equal(previewHash, BoundedHash(previewPath));
                await PreflightAsync();
                Assert.Equal(validationHash, BoundedHash(validationPath));
                Assert.Equal(previewHash, BoundedHash(previewPath));
            }

            var ledger = new D7CommissionLedger(ledgerPath, binding, successor);
            if (successor is null)
            {
                await FinalPreflightAsync();
                ledger.Claim(preview.GetProperty("binding"), Field(preview, "bindingSha256"), suppliedConfirmation);
            }
            else
            {
                await ledger.ClaimSuccessorAsync(preview.GetProperty("binding"), Field(preview, "bindingSha256"),
                    suppliedConfirmation, FinalPreflightAsync, token);
            }

            facts["cohortCommissioned"] = true;
            facts["generationAdmissionEnabled"] = true;
            ledger.WriteOnce("validated-preview.json", new { ValidationSha256 = validationHash, PreviewSha256 = previewHash });
            facts["stage"] = "ClaimConsumed";
            await SaveAsync();
            await RequireModelsAsync();
            void Register(IServiceCollection services)
            {
                services.AddSingleton<IContractAwareAdmissionGate>(ledger);
                services.AddSingleton(defaults);
                services.AddSingleton<IModelCatalog>(catalog);
                services.AddSingleton<IChatClientFactory>(provider =>
                    new ActualCandidateEngineerFactory(provider.GetRequiredService<ILoggerFactory>(), model));
            }

            var previousPins = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, JsonSerializer.Serialize(pins, CandidatePreparationJson));
            var projects = new List<string>();
            var candidates = new List<object>();
            facts["candidates"] = candidates;
            try
            {
                using var local = TestHost.Open(CohortHostDirectory(workspace, true), retainDataDirectory: true, qualificationServices: Register);
                var services = local.Services;
                ledger.AttachServices(services);
                var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                foreach (var scenario in BoundedScenarios)
                {
                    facts["stage"] = scenario + ":Planning";
                    await SaveAsync();
                    var requestId = binding.Preparation.Scenarios.Single(item => item.Scenario == scenario).RequestId;
                    await using (var db = await contexts.CreateDbContextAsync(token))
                    {
                        Assert.False(await db.Projects.AnyAsync(p => p.RequestId == requestId, token));
                    }

                    await RequireHistoricalInputsAsync();
                    await RequireModelsAsync();
                    var planned = await CreateActualCandidatePlanAsync(services, scenario, model, token,
                        boundedRequestId: requestId, contractAware: true);
                    Assert.DoesNotContain(planned.Project.Value, projects);
                    projects.Add(planned.Project.Value);
                    await using (var db = await contexts.CreateDbContextAsync(token))
                    {
                        Assert.False(await db.EngineeringRuns.AnyAsync(r => r.ProjectId == planned.Project, token));
                    }

                    var grant = ledger.Reserve(scenario, requestId, planned.Plan);
                    facts["stage"] = scenario + ":ActualEngineering";
                    facts["actualInferenceRequested"] = true;
                    await SaveAsync();
                    var started = await services.GetRequiredService<EngineeringService>().StartAsync(planned.Project,
                        new StartEngineeringRunRequest(planned.Plan.Revision, planned.Plan.PlanSha256), token,
                        grant);
                    var jobId = started.Run.JobId ?? throw new InvalidOperationException("Engineering job not attached.");
                    ledger.WriteOnce(scenario + ".run", new { ProjectId = planned.Project.Value, RunId = started.Run.Id, JobId = jobId.Value });
                    var job = await services.GetRequiredService<JobRunner>().WaitAsync(jobId, token);
                    ledger.WriteOnce(scenario + ".job-result", new { State = job.State.ToString(), job.ErrorCode });
                    Assert.Equal(JobState.Succeeded, job.State);
                    facts["stage"] = scenario + ":MandatorySourceDiagnostic";
                    await SaveAsync();
                    async Task GateAsync(VerificationSource source, StaticWebVerificationScopePreview scope, CancellationToken cancellation)
                    {
                        RequirePins();
                        var name = scenario + ".source.json";
                        ledger.WriteOnce(name, new
                        {
                            Scope = scope,
                            SourceFiles = source.State.Sources.OrderBy(f => f.Path, StringComparer.Ordinal).ToArray(),
                        });
                        var file = Path.Combine(ledger.DirectoryPath, name);
                        var (result, exit) = await RunBoundedDiagnosticAsync(pins, "diagnose", file, scope.SourceFingerprint!, cancellation);
                        ledger.WriteOnce(scenario + ".diagnostic.json", result);
                        RequirePins();
                        var packageHash = BoundedHash(file);
                        RequireCleanBoundedDiagnostic(result, exit, scope.SourceFingerprint!, packageHash);
                        var receipt = new BoundedSourceDiagnosticReceipt(BoundedSourceDiagnostic.Version, planned.Project.Value,
                            source.State.Run.Id, scope.SourceFingerprint!, scope.LineageSha256!, scope.PlanSha256,
                            scope.SpecificationSha256, scope.ArchitectureSha256, BoundedSourceDiagnostic.CriteriaSha256(source),
                            authorityDigest, binding.Preparation.DiagnosticSha256, packageHash, CanonicalJson.Hash(result).Value,
                            Field(result, "disposition"));
                        await using var db = await contexts.CreateDbContextAsync(cancellation);
                        await EfBoundedSourceDiagnosticEvidence.RecordAsync(db, planned.Project, receipt, cancellation);
                        ledger.WriteOnce(scenario + ".diagnostic-receipt.json", receipt);
                    }

                    ActualCandidateReviewPackage candidate;
                    try
                    {
                        candidate = await CaptureActualCandidateAsync(services, scenario, planned.Project, started.Run.Id,
                            commit, model, digest, qa, qaDigest, server, pins, receipts, token, allowScopeRejection: true,
                            sourceDiagnosticGate: GateAsync);
                    }
                    catch (CandidateScopeRejectedException rejection)
                    {
                        ledger.WriteOnce(scenario + ".scope-rejected.json", rejection.Evidence);
                        throw;
                    }

                    ledger.WriteOnce(scenario + ".review.json", candidate);
                    facts["stage"] = scenario + ":IndependentCompletionReadback";
                    await SaveAsync();
                    await ledger.CompleteAsync(candidate, token);
                    candidates.Add(new { Scenario = scenario, candidate.ProjectId, candidate.RunId, candidate.PackageSha256 });
                    await SaveAsync();
                }

                Assert.Equal(2, projects.Distinct(StringComparer.Ordinal).Count());
            }
            finally
            {
                Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, previousPins);
            }

            await RequireHistoricalInputsAsync();
            Assert.Equal(validationHash, BoundedHash(validationPath));
            Assert.Equal(previewHash, BoundedHash(previewPath));
            await RequireModelsAsync();
            ledger.WriteOnce("complete.json", new { BindingSha256 = authorityDigest, Candidates = candidates });
            facts["stage"] = d9 ? "CompleteD9SourceOnlyCohort" : "CompleteD7SourceOnlyCohort";
            facts["passed"] = true;
        }
        catch (Exception error)
        {
            facts["failureType"] = error.GetType().FullName;
            facts["failureSourceFrames"] = new StackTrace(error, true).GetFrames()
                .Where(frame => frame.GetFileName() is { } name && Path.GetFileName(name).StartsWith("Actual", StringComparison.Ordinal))
                .Take(8).Select(frame => new { File = Path.GetFileName(frame.GetFileName()), Line = frame.GetFileLineNumber() }).ToArray();
            throw;
        }
        finally
        {
            await SaveAsync();
        }
    }
}
