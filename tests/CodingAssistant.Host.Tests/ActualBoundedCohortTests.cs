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
    private const string BoundedDiagnosticScript = "tools/m4/v2_source_contract_diagnostic.mjs";
    private const string BoundedPreflightScript = "tools/m4/v2_candidate_source_preflight.mjs";
    private const string BoundedFrozenBuild = "tools/m4/static_web_candidate_build.mjs";

    private static string BoundedHash(string path) => Sha256Hex.Of(File.ReadAllBytes(path)).Value;

    private static void RequireBoundedPins(BoundedCommissionBinding binding, NativeEvaluationBinderPins pins)
    {
        EvaluationBinderPins.RequireFile(pins.NodeExecutable, binding.NodeSha256);
        EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, BoundedDiagnosticScript), binding.DiagnosticSha256);
        EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, BoundedPreflightScript), binding.PreflightSha256);
        EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, BoundedFrozenBuild), binding.FrozenBuildSha256);
        Assert.Equal(pins.ModulePins[BoundedFrozenBuild], binding.FrozenBuildSha256);
    }

    private static async Task<(JsonElement Result, int Exit)> RunBoundedDiagnosticAsync(NativeEvaluationBinderPins pins,
        string mode, string file, string fingerprint, CancellationToken token)
    {
        PrivateDataDirectory.ValidateFile(file);
        var fileHash = BoundedHash(file);
        var info = new ProcessStartInfo(pins.NodeExecutable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("NODE_", StringComparison.OrdinalIgnoreCase) ||
            k.Equals("OPENSSL_CONF", StringComparison.OrdinalIgnoreCase) || k.Equals("OPENSSL_MODULES", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            info.Environment.Remove(key);
        }

        foreach (var argument in new[] { Path.Combine(pins.RepositoryRoot, BoundedDiagnosticScript), mode, file, fileHash, fingerprint })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Source diagnostic did not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var raw = await stdout;
            Assert.Empty(await stderr);
            Assert.InRange(raw.Length, 1, 65536);
            using var result = JsonDocument.Parse(raw);
            Assert.Equal(fileHash, BoundedHash(file));
            return (result.RootElement.Clone(), process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    private static void RequireCleanBoundedDiagnostic(JsonElement result, int exit, string source, string fileHash)
    {
        Assert.Equal("calculation-journal-source-diagnostic-v1", Field(result, "version"));
        Assert.Equal("SOURCE_ONLY_CONTRACT_DIAGNOSTIC", Field(result, "classification"));
        Assert.Equal(source, Field(result, "sourceSha256"));
        Assert.Equal(fileHash, Field(result, "packageSha256"));
        foreach (var flag in new[] { "generatedSourceExecuted", "executionEnabled", "runtimeQualified", "productAccepted", "coverageApproved" })
        {
            Assert.False(result.GetProperty(flag).GetBoolean());
        }

        Assert.Equal("NO_KNOWN_SOURCE_CONTRACT_VIOLATIONS", Field(result, "disposition"));
        Assert.Equal(0, exit);
        Assert.Empty(result.GetProperty("findings").EnumerateArray());
        Assert.True(result.GetProperty("buildPreflight").GetProperty("passed").GetBoolean());
        var actual = result.GetProperty("criterionDiagnostics").EnumerateArray().ToArray();
        var expected = QualifiedCalculatorOutline.Tasks.SelectMany(task =>
            task.AcceptanceCriteria.Select((criterion, index) => (Id: task.Id + ":" + (index + 1), Text: criterion))).ToArray();
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].Id, Field(actual[i], "id"));
            Assert.Equal(expected[i].Text, Field(actual[i], "text"));
            Assert.Equal("NOT_VERIFIED", Field(actual[i], "verification"));
            Assert.Empty(actual[i].GetProperty("findings").EnumerateArray());
        }
    }

    [Theory]
    [InlineData("SOURCE_CONTRACT_VIOLATIONS", 2)]
    [InlineData("SOURCE_REVIEW_REQUIRED", 2)]
    [InlineData("NO_KNOWN_SOURCE_CONTRACT_VIOLATIONS", 2)]
    public void Bounded_diagnostic_refusal_cannot_pass_the_mapping_gate(string disposition, int exit)
    {
        var source = new string('a', 64);
        var file = new string('b', 64);
        var result = JsonSerializer.SerializeToElement(new
        {
            Version = "calculation-journal-source-diagnostic-v1",
            Classification = "SOURCE_ONLY_CONTRACT_DIAGNOSTIC",
            SourceSha256 = source,
            PackageSha256 = file,
            Disposition = disposition,
            GeneratedSourceExecuted = false,
            ExecutionEnabled = false,
            RuntimeQualified = false,
            ProductAccepted = false,
            CoverageApproved = false,
        }, CandidatePreparationJson);
        Assert.NotNull(Record.Exception(() => RequireCleanBoundedDiagnostic(result, exit, source, file)));
    }

    private static async Task<(BoundedCommissionBinding Binding, NativeEvaluationBinderPins Pins, string[] Receipts)>
        CaptureBoundedCommissionAsync(string workspace, string commit, string draftFile, string repairReport, CancellationToken token)
    {
        var draftHash = BoundedHash(draftFile);
        var repairHash = BoundedHash(repairReport);
        var draft = await ReadBoundedJsonAsync(draftFile, token);
        Assert.Equal(BoundedDraftHash, Field(draft, "planSha256"));
        var plan = draft.GetProperty("plan");
        Assert.Equal("34822ed4de207a6588b86b4747207018a809c571", Field(plan, "implementationCommit"));
        Assert.Equal(repairHash, Field(plan.GetProperty("historicalEvidence"), "reportSha256"));
        var original = await ReadBoundedJsonAsync(Path.Combine(OriginalWorkspace, "positive.review.json"), token);
        var package = original.Deserialize<ActualCandidateReviewPackage>(CandidatePreparationJson)!;
        var pins = package.BinderPins;
        Assert.Equal(Path.GetFullPath(Environment.GetEnvironmentVariable("CA_V8_REPO")!), pins.RepositoryRoot);
        var history = await CaptureBoundedHistoryAsync(workspace, commit, repairReport, token);
        var binding = new BoundedCommissionBinding("v8-bounded-cohort-commission-v1", commit, BoundedDraftHash,
            draftHash, repairHash, history, BoundedHash(Path.Combine(pins.RepositoryRoot, BoundedDiagnosticScript)),
            BoundedHash(Path.Combine(pins.RepositoryRoot, BoundedPreflightScript)), pins.NodeSha256,
            pins.ModulePins[BoundedFrozenBuild], plan.GetProperty("proposedModelPins").Clone(),
            Sha256Hex.Of(BoundedDraftHash + ":positive").Value[..32],
            Sha256Hex.Of(BoundedDraftHash + ":negative-history-persistence").Value[..32]);
        RequireBoundedPins(binding, pins);
        var (reconstructed, exit) = await RunBoundedDiagnosticAsync(pins, "prepare", repairReport,
            "34822ed4de207a6588b86b4747207018a809c571", token);
        Assert.Equal(0, exit);
        Assert.Equal(BoundedDraftHash, Field(reconstructed, "planSha256"));
        Assert.Equal(CanonicalJson.Hash(draft), CanonicalJson.Hash(reconstructed));
        RequireBoundedPins(binding, pins);
        Assert.Equal(draftHash, BoundedHash(draftFile));
        Assert.Equal(repairHash, BoundedHash(repairReport));
        Assert.NotEqual(binding.PositiveRequestId, binding.NegativeRequestId);
        return (binding, pins, package.HistoricalReceiptNames.ToArray());
    }

    [Fact]
    public async Task Actual_bounded_cohort_preparation_or_commission()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_BOUNDED_COHORT") != "1")
        {
            Assert.Skip("Explicit owner-local bounded cohort preparation or commissioning.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing bounded cohort input: " + key);
        var phase = Required("CA_V8_BOUNDED_PHASE");
        Assert.Contains(phase, new[] { "Prepare", "Commission" });
        var commit = Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        var report = Path.GetFullPath(Required("CA_V8_REPORT"));
        var workspace = Path.GetDirectoryName(report)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        var draft = Path.GetFullPath(Required("CA_V8_BOUNDED_DRAFT"));
        var repair = Path.GetFullPath(Required("CA_V8_BOUNDED_REPAIR"));
        var ledger = new BoundedCommissionLedger(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant-V8-BoundedCohort", BoundedDraftHash));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(90));
        var token = deadline.Token;
        var facts = new Dictionary<string, object?>
        {
            ["commit"] = commit,
            ["phase"] = phase,
            ["stage"] = "HistoricalRecapture",
            ["passed"] = false,
            ["cohortCommissioned"] = false,
            ["actualInferenceRequested"] = false,
            ["generatedSourceExecuted"] = false,
            ["executionEnabled"] = false,
            ["coverageApproved"] = false,
            ["runtimeQualified"] = false,
            ["productAccepted"] = false,
        };
        async Task SaveAsync()
        {
            await File.WriteAllTextAsync(report + ".tmp", JsonSerializer.Serialize(facts, CandidatePreparationJson), CancellationToken.None);
            File.Move(report + ".tmp", report, overwrite: true);
        }

        try
        {
            await SaveAsync();
            Assert.False(ledger.Consumed, "Cohort authority already consumed; no restart or replay.");
            var (binding, pins, receipts) = await CaptureBoundedCommissionAsync(workspace, commit, draft, repair, token);
            facts["binding"] = binding;
            facts["bindingSha256"] = binding.Digest();
            facts["confirmation"] = binding.Confirmation();
            facts["historicalEvidenceReadbackPassed"] = true;
            if (phase == "Prepare")
            {
                facts["stage"] = "AwaitingExactCohortAuthorization";
                facts["passed"] = true;
                return;
            }

            var prior = await ReadBoundedJsonAsync(Path.GetFullPath(Required("CA_V8_BOUNDED_PREVIEW")), token);
            Assert.Equal("Prepare", Field(prior, "phase"));
            Assert.Equal("AwaitingExactCohortAuthorization", Field(prior, "stage"));
            Assert.True(prior.GetProperty("passed").GetBoolean());
            Assert.True(prior.GetProperty("historicalEvidenceReadbackPassed").GetBoolean());
            Assert.False(prior.GetProperty("cohortCommissioned").GetBoolean());
            Assert.False(prior.GetProperty("actualInferenceRequested").GetBoolean());
            Assert.Equal(binding.Digest(), Field(prior, "bindingSha256"));
            Assert.Equal(binding.Digest(), CanonicalJson.Hash(prior.GetProperty("binding")).Value);
            Assert.Equal(binding.Confirmation(), Field(prior, "confirmation"));
            Assert.Equal(binding.Confirmation(), Required("CA_V8_BOUNDED_CONFIRMATION"));

            // Single irreversible claim before model access or any new project/plan/job mutation.
            ledger.Claim(binding, Required("CA_V8_BOUNDED_CONFIRMATION"));
            facts["cohortCommissioned"] = true;
            facts["stage"] = "ModelPins";
            await SaveAsync();
            var defaults = new ModelDefaults();
            var catalog = new OllamaModelCatalog();
            var model = Field(binding.ModelPins, "coder");
            var digest = Field(binding.ModelPins, "coderDigest");
            var qa = Field(binding.ModelPins, "qa");
            var qaDigest = Field(binding.ModelPins, "qaDigest");
            var server = Field(binding.ModelPins, "serverVersion");
            async Task RequireModelsAsync()
            {
                Assert.Equal(model, defaults.Coder);
                Assert.Equal(qa, defaults.Qa);
                Assert.Equal(Field(binding.ModelPins, "reviewer"), defaults.Reviewer);
                Assert.Equal(digest, await catalog.DigestAsync(model, token));
                Assert.Equal(qaDigest, await catalog.DigestAsync(qa, token));
                Assert.Equal(Field(binding.ModelPins, "reviewerDigest"), await catalog.DigestAsync(defaults.Reviewer, token));
                Assert.Equal(server, await catalog.ReadAsync(token));
            }

            await RequireModelsAsync();
            void Register(IServiceCollection services)
            {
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
                var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                foreach (var scenario in BoundedScenarios)
                {
                    facts["stage"] = scenario + ":Planning";
                    await SaveAsync();
                    var requestId = binding.RequestId(scenario);
                    await using (var db = await contexts.CreateDbContextAsync(token))
                    {
                        Assert.False(await db.Projects.AnyAsync(p => p.RequestId == requestId, token));
                    }

                    RequireBoundedPins(binding, pins);
                    await RequireModelsAsync();
                    var planned = await CreateActualCandidatePlanAsync(services, scenario, model, token,
                        boundedRequestId: requestId);
                    Assert.DoesNotContain(planned.Project.Value, projects);
                    projects.Add(planned.Project.Value);
                    await using (var db = await contexts.CreateDbContextAsync(token))
                    {
                        Assert.False(await db.EngineeringRuns.AnyAsync(r => r.ProjectId == planned.Project, token));
                    }

                    ledger.Reserve(binding, scenario, planned.Project.Value, planned.Plan.PlanSha256);
                    facts["stage"] = scenario + ":ActualEngineering";
                    facts["actualInferenceRequested"] = true;
                    await SaveAsync();
                    var started = await services.GetRequiredService<EngineeringService>().StartAsync(planned.Project,
                        new StartEngineeringRunRequest(planned.Plan.Revision, planned.Plan.PlanSha256), token,
                        new BoundedGenerationAdmission(binding.Digest(), binding.DraftSha256, scenario, requestId,
                            planned.Project.Value, planned.Plan.PlanSha256, model));
                    var jobId = started.Run.JobId ?? throw new InvalidOperationException("Engineering job not attached.");
                    ledger.WriteOnce(scenario + ".run", new { ProjectId = planned.Project.Value, RunId = started.Run.Id, JobId = jobId.Value });
                    var job = await services.GetRequiredService<JobRunner>().WaitAsync(jobId, token);
                    ledger.WriteOnce(scenario + ".job-result", new { State = job.State.ToString(), job.ErrorCode });
                    Assert.Equal(JobState.Succeeded, job.State);
                    facts["stage"] = scenario + ":MandatorySourceDiagnostic";
                    await SaveAsync();
                    async Task GateAsync(VerificationSource source, StaticWebVerificationScopePreview scope, CancellationToken cancellation)
                    {
                        RequireBoundedPins(binding, pins);
                        var name = scenario + ".source.json";
                        ledger.WriteOnce(name, new
                        {
                            Scope = scope,
                            SourceFiles = source.State.Sources.OrderBy(f => f.Path, StringComparer.Ordinal).ToArray(),
                        });
                        var file = Path.Combine(ledger.DirectoryPath, name);
                        var (result, exit) = await RunBoundedDiagnosticAsync(pins, "diagnose", file, scope.SourceFingerprint!, cancellation);
                        ledger.WriteOnce(scenario + ".diagnostic.json", result);
                        RequireBoundedPins(binding, pins);
                        var packageHash = BoundedHash(file);
                        RequireCleanBoundedDiagnostic(result, exit, scope.SourceFingerprint!, packageHash);
                        var receipt = new BoundedSourceDiagnosticReceipt(BoundedSourceDiagnostic.Version, planned.Project.Value,
                            source.State.Run.Id, scope.SourceFingerprint!, scope.LineageSha256!, scope.PlanSha256,
                            scope.SpecificationSha256, scope.ArchitectureSha256, BoundedSourceDiagnostic.CriteriaSha256(source),
                            binding.Digest(), binding.DiagnosticSha256, packageHash, CanonicalJson.Hash(result).Value,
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
                    candidates.Add(new { Scenario = scenario, candidate.ProjectId, candidate.RunId, candidate.PackageSha256 });
                    await SaveAsync();
                }

                Assert.Equal(2, projects.Distinct(StringComparer.Ordinal).Count());
            }
            finally
            {
                Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, previousPins);
            }

            Assert.Equal(binding.HistoricalEvidenceSha256, await CaptureBoundedHistoryAsync(workspace, commit, repair, token));
            Assert.Equal(binding.DraftFileSha256, BoundedHash(draft));
            Assert.Equal(binding.RepairReportSha256, BoundedHash(repair));
            RequireBoundedPins(binding, pins);
            await RequireModelsAsync();
            ledger.WriteOnce("complete.json", new { BindingSha256 = binding.Digest(), Candidates = candidates });
            facts["stage"] = "CompleteSourceOnlyCohort";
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
