using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D10Accepted = "49205c9233cfb7689c9e9c67000c51ea5cfdc01c";
    private const string D11Version = "v8-corrective-qualification-d11-v1";
    private const string D9Consumed = "bd0d527a1eda66a79709eaeb888e4effc65b2f454dedb23f812a963ad5f6cd41";
    private static string D11Draft => Sha256Hex.Of(D11Version + ":" + ContractAwareDraftId).Value;

    private static ContractAwareScenario ReviewD11Scenario(string scenario, string model)
    {
        var old = ReviewContractAwareScenario(scenario, model);
        var outline = old.Outline with
        {
            TestStrategy = [.. old.Outline.TestStrategy, EngineeringSourceQuality.PlanMarker,
                "Task source contract: v2|arithmetic|1|index.html|button|literal-name|2\n" +
                "Task source contract: v2|arithmetic|1|index.html|button|literal-name|Add\n" +
                "Task source contract: v2|arithmetic|1|index.html|button|literal-name|3\n" +
                "Task source contract: v2|arithmetic|1|index.html|button|literal-name|Equals",
                "Task source contract: v2|arithmetic|4|index.html|button|literal-name|Clear\n" +
                "Task source contract: v2|history|1|index.html|button|literal-name|Back recall\n" +
                "Task source contract: v2|history|1|index.html|button|literal-name|History"],
        };
        outline = ImplementationOutline.Validate(outline);
        var templateId = ProjectId.Parse(Sha256Hex.Of(D11Draft + ":template:" + scenario).Value[..32]);
        var plan = BuildCandidatePlanning(templateId, model, old.Specification, outline, DateTimeOffset.UnixEpoch).Plan;
        return old with
        {
            RequestId = Sha256Hex.Of(D11Draft + ":" + scenario).Value[..32],
            Outline = outline,
            TemplateProjectId = templateId.Value,
            TemplateSpecificationSha256 = plan.SpecificationSha256,
            TemplateArchitectureSha256 = plan.ArchitectureSha256,
            TemplatePlanSha256 = plan.PlanSha256,
        };
    }

    private sealed record D11Preparation(string Version, string DraftId, string Commit, string D10Commit,
        string D10EvidenceSha256, string ConsumedD9Binding, string D9LedgerSha256,
        string D9ReadbackSha256, string D4LedgerSha256, string D8LedgerSha256,
        string DiagnosticSha256, string PreflightSha256, string BinderPinsSha256,
        JsonElement ModelPins, ContractAwareScenario[] Scenarios,
        int MaximumInitialGenerationsPerScenario, int MaximumModelAttemptsPerTask,
        int MaximumPositiveCorrectiveAdmissions, int MaximumNegativeCorrectiveAdmissions, string[] ProposedPaths)
    {
        public string Digest() => CanonicalJson.Hash(this).Value;
    }

    private static void RequireD11Acceptance(JsonElement evidence)
    {
        Assert.Equal(D10Accepted, Field(evidence, "commit"));
        Assert.Equal("feature/v8-actual-candidate-qualification", Field(evidence, "branch"));
        Assert.Equal("Passed", Field(evidence, "status"));
        Assert.Equal("V8_SOURCE_QUALITY_CONVERGENCE_PASS", Field(evidence, "marker"));
        Assert.Equal("ModelFree", Field(evidence, "mode"));
        Assert.True(evidence.GetProperty("retainedD9ReadbackPassed").GetBoolean());
        Assert.True(Sha256Hex.IsValid(Field(evidence, "reproducedDiagnosticSha256")));
        foreach (var flag in new[] { "actualInferenceRequested", "cohortCommissioned", "generatedSourceExecuted",
            "executionEnabled", "coverageApproved", "runtimeQualified", "productAccepted" })
        {
            Assert.False(evidence.GetProperty(flag).GetBoolean());
        }

        var stages = evidence.GetProperty("stages").EnumerateArray().ToArray();
        Assert.Equal(new[] { "format", "build", "retained-diagnostic", "source-quality-domain",
            "source-quality-agent", "lineage", "backend", "ef" }, stages.Select(stage => Field(stage, "name")));
        Assert.All(stages, stage => Assert.Equal(0, stage.GetProperty("exitCode").GetInt32()));
    }

    private static void RequireD11Exact(D11Preparation expected, JsonElement supplied, string digest)
    {
        if (digest != expected.Digest() || CanonicalJson.Hash(supplied).Value != expected.Digest())
        {
            throw new InvalidOperationException("D11 preparation does not match the exact independently reconstructed binding.");
        }
    }

    [Fact]
    public void D11_preparation_preserves_oracle_and_distinct_identities()
    {
        const string model = "qwen2.5-coder:14b";
        var positive = ReviewD11Scenario("positive", model);
        var negative = ReviewD11Scenario("negative-history-persistence", model);
        foreach (var scenario in new[] { positive, negative })
        {
            var old = ReviewContractAwareScenario(scenario.Scenario, model);
            Assert.Equal(old.Specification, scenario.Specification);
            Assert.Equal(CanonicalJson.Hash(old.Outline.Tasks), CanonicalJson.Hash(scenario.Outline.Tasks));
            Assert.Equal(old.ExpectedOutcome, scenario.ExpectedOutcome);
            Assert.Equal(old.DeliberateFailureCriteria, scenario.DeliberateFailureCriteria);
            Assert.NotEqual(old.RequestId, scenario.RequestId);
            Assert.NotEqual(old.TemplateProjectId, scenario.TemplateProjectId);
            Assert.Contains(EngineeringSourceQuality.PlanMarker, scenario.Outline.TestStrategy);
            Assert.Contains("named 'Back recall'", TaskSourceContract.Describe(scenario.Outline, "history", true));
            Assert.Equal(scenario.TemplatePlanSha256, ReviewD11Scenario(scenario.Scenario, model).TemplatePlanSha256);
        }

        Assert.NotEqual(positive.RequestId, negative.RequestId);
        Assert.NotEqual(positive.TemplateProjectId, negative.TemplateProjectId);
        Assert.Equal(positive.Outline.Tasks.SelectMany(task => task.AcceptanceCriteria),
            negative.Outline.Tasks.SelectMany(task => task.AcceptanceCriteria));
        Assert.Equal(new[] { "history:2", "history:3" }, negative.DeliberateFailureCriteria);
    }

    [Fact]
    public void D11_preparation_binding_refuses_tampering_and_budget_expansion()
    {
        var hash = new string('a', 64);
        var binding = new D11Preparation(D11Version, D11Draft, new string('b', 40), D10Accepted,
            hash, D9Consumed, hash, hash, hash, hash, hash, hash, hash,
            JsonSerializer.SerializeToElement(new { coder = "qwen2.5-coder:14b" }),
            BoundedScenarios.Select(scenario => ReviewD11Scenario(scenario, "qwen2.5-coder:14b")).ToArray(),
            1, 3, 2, 0, ["app.js", "index.html", "styles.css"]);
        JsonElement Element(D11Preparation value) => JsonSerializer.SerializeToElement(value, CandidatePreparationJson);
        RequireD11Exact(binding, Element(binding), binding.Digest());
        foreach (var altered in new[]
        {
            binding with { DraftId = ContractAwareDraftId },
            binding with { D10EvidenceSha256 = new string('c', 64) },
            binding with { MaximumPositiveCorrectiveAdmissions = 3 },
            binding with { MaximumNegativeCorrectiveAdmissions = 1 },
            binding with { MaximumInitialGenerationsPerScenario = 2 },
            binding with { ProposedPaths = ["app.js", "extra.js"] },
            binding with { Scenarios = [binding.Scenarios[1], binding.Scenarios[0]] },
        })
        {
            Assert.Throws<InvalidOperationException>(() => RequireD11Exact(binding, Element(altered), altered.Digest()));
        }
    }

    private static async Task<string> ReadD11HistoricalRunAsync(JsonElement package, D7CommissionBinding prior,
        JsonElement admission, JsonElement run, CancellationToken token)
    {
        var project = ProjectId.Parse(Field(run, "projectId"));
        var runId = Field(run, "runId");
        var jobId = JobId.Parse(Field(run, "jobId"));
        var storage = new SqliteDatabase(Path.Combine(OriginalWorkspace, "host"));
        storage.ValidateFiles();
        var lockPath = Path.Combine(storage.Directory, NativeOwnerLease.FileName);
        PrivateDataDirectory.ValidateFile(lockPath);
        using var owner = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var connectionString = new SqliteConnectionStringBuilder(storage.ConnectionString) { Mode = SqliteOpenMode.ReadOnly };
        await using var connection = new SqliteConnection(connectionString.ToString());
        await connection.OpenAsync(token);
        using var tx = connection.BeginTransaction(deferred: true);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.UseTransactionAsync(tx, token);
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, runId, token);
        var scope = StaticWebVerificationScope.Preview(source);
        var retainedScope = package.GetProperty("scope");
        Assert.Equal(CanonicalJson.Hash(retainedScope), CanonicalJson.Hash(scope));
        Assert.False(scope.ExecutionEnabled);
        Assert.False(source.SourceDiagnosticCurrent);
        Assert.Equal(EngineeringRunStatus.Generated, source.State.Run.Status);
        Assert.Equal<JobId?>(jobId, source.State.Run.JobId);
        Assert.Equal(CanonicalJson.Hash(package.GetProperty("sourceFiles")),
            CanonicalJson.Hash(source.State.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray()));
        var positive = Assert.Single(prior.Preparation.Scenarios, item => item.Scenario == "positive");
        var negative = Assert.Single(prior.Preparation.Scenarios, item => item.Scenario == "negative-history-persistence");
        var model = Field(prior.Preparation.ModelPins, "coder");
        var expected = BuildCandidatePlanning(project, model, positive.Specification, positive.Outline, DateTimeOffset.UnixEpoch).Plan;
        Assert.Equal(expected.PlanSha256, scope.PlanSha256);
        Assert.Equal(positive.Specification, source.State.Planning.Specification!.Content);
        Assert.Equal(positive.OutlineSha256, CanonicalJson.Hash(source.State.Planning.RequireCurrentApprovedPlan().Outline).Value);
        Assert.Equal(positive.RequestId, (await db.Projects.AsNoTracking().SingleAsync(row => row.Id == project, token)).RequestId);
        Assert.False(await db.Projects.AnyAsync(row => row.RequestId == negative.RequestId, token));
        var job = await db.Jobs.AsNoTracking().SingleAsync(row => row.Id == jobId, token);
        Assert.Equal<ProjectId?>(project, job.ProjectId);
        Assert.Equal(JobState.Succeeded, job.State);
        var grant = new BoundedGenerationAdmission(D9Consumed, ContractAwareDraftId, "positive",
            positive.RequestId, project.Value, scope.PlanSha256, model);
        Assert.Equal(grant.ProjectId, Field(admission, "projectId"));
        Assert.Equal(grant.PlanSha256, Field(admission, "planSha256"));
        Assert.Equal(D9Consumed, Field(admission, "bindingSha256"));
        var admissionRow = await db.ActivityEvents.AsNoTracking().SingleAsync(row =>
            row.ProjectId == project && row.Kind == "BoundedGenerationAdmitted", token);
        using var payload = JsonDocument.Parse(admissionRow.PayloadJson!);
        Assert.Equal(grant.Digest(), CanonicalJson.Hash(payload.RootElement.GetProperty("grant")).Value);
        Assert.Equal(runId, Field(payload.RootElement, "runId"));
        Assert.False(await db.ActivityEvents.AnyAsync(row => row.ProjectId == project &&
            (row.Kind == "BehavioralMappingApproved" || row.Kind == "BoundedSourceDiagnosticRecorded"), token));
        var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(row => row.RunId == runId)
            .OrderBy(row => row.Sequence).ToArrayAsync(token);
        Assert.NotEmpty(writes);
        Assert.Equal(SourceFingerprints.OfAny([]), writes[0].BeforeSourceSha256);
        Assert.Equal(scope.SourceFingerprint, writes[^1].AfterSourceSha256);
        Assert.Equal(writes.Length, writes.Select(write => write.LeaseId).Distinct().Count());
        var chain = new List<object>();
        for (var i = 0; i < writes.Length; i++)
        {
            var write = writes[i];
            if (i > 0)
            {
                Assert.Equal(writes[i - 1].AfterSourceSha256, write.BeforeSourceSha256);
            }

            var proof = await db.EngineeringSourceProvenance.AsNoTracking().SingleAsync(row =>
                row.RunId == runId && row.LeaseId == write.LeaseId, token);
            var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(row =>
                row.ProjectId == project && row.Id == write.LeaseId, token);
            Assert.Equal(AgentRole.SoftwareEngineer, lease.Role);
            Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
            Assert.Equal(model, lease.Model);
            Assert.Equal(Field(prior.Preparation.ModelPins, "coderDigest"), lease.ModelDigest);
            Assert.Equal(scope.PlanSha256, proof.PlanSha256);
            Assert.Equal(EngineeringRunState.ReferenceFor(runId, proof.WorkItemId), lease.ReferenceId);
            Assert.Equal(write.BeforeSourceSha256, proof.BeforeSourceSha256);
            Assert.Equal(write.BeforeSourceSha256, lease.SourceSha256);
            Assert.Equal(write.AfterSourceSha256, proof.AfterSourceSha256);
            Assert.True(Sha256Hex.IsValid(proof.ChangesSha256));
            Assert.True(Sha256Hex.IsValid(lease.ResponseSha256));
            chain.Add(new
            {
                write.Sequence,
                write.LeaseId,
                write.BeforeSourceSha256,
                write.AfterSourceSha256,
                proof.WorkItemId,
                proof.ChangesSha256,
                lease.ResponseSha256,
                lease.ModelDigest
            });
        }

        var digest = CanonicalJson.Hash(new { Scope = scope, Chain = chain }).Value;
        await tx.RollbackAsync(token);
        return digest;
    }

    [Fact]
    public async Task D11_owner_read_only_preparation()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_D11_PREPARE") != "1")
        {
            Assert.Skip("Explicit owner-local D11 preparation only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing D11 input: " + key);
        var commit = Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        var report = Path.GetFullPath(Required("CA_V8_REPORT"));
        var workspace = Path.GetDirectoryName(report)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        var d10Path = Required("CA_V8_D10_EVIDENCE");
        var d10Hash = BoundedHash(d10Path);
        var d10 = await ReadValidationAsync(d10Path, Token);
        RequireD11Acceptance(d10);
        var (originalBinding, prior, pins, _, _, _) = await ReconstructD7BindingAsync(workspace, D8Commit,
            Required("CA_V8_BOUNDED_DRAFT"), Required("CA_V8_BOUNDED_REPAIR"), Required("CA_V8_D5_EVIDENCE"),
            Required("CA_V8_D6_EVIDENCE"), Required("CA_V8_D6_REVIEW"), Token);
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant-V8-ContractAwareCohort");
        var d8Ledger = Path.Combine(root, ContractAwareDraftId);
        var d9Ledger = D9LedgerPath(d8Ledger);
        var d7Validation = Required("CA_V8_D7_EVIDENCE");
        var d7Preview = Required("CA_V8_D7_PREVIEW");
        var d8Report = Required("CA_V8_D8_REPORT");
        var d8Hash = BoundedHash(d8Report);
        RequireD8Failure(await ReadBoundedJsonAsync(d8Report, Token), originalBinding);
        var d8LedgerHash = await ReadD8LedgerAsync(d8Ledger, originalBinding, BoundedHash(d7Validation),
            BoundedHash(d7Preview), Token);
        var names = new[] { "commission.claim", "positive.admission", "positive.diagnostic.json", "positive.dispatch",
            "positive.host-admission", "positive.job-result", "positive.run", "positive.source.json", "validated-preview.json" };
        string Snapshot()
        {
            Assert.Equal(names, Directory.EnumerateFileSystemEntries(d9Ledger).Select(file => Path.GetFileName(file)!).Order(StringComparer.Ordinal));
            foreach (var name in names)
            {
                PrivateDataDirectory.ValidateFile(Path.Combine(d9Ledger, name));
                Assert.Equal(Field(d10.GetProperty("retainedD9Hashes"), name), BoundedHash(Path.Combine(d9Ledger, name)));
            }

            return CanonicalJson.Hash(names.Select(name => new { Name = name, Sha256 = BoundedHash(Path.Combine(d9Ledger, name)) }).ToArray()).Value;
        }

        var d9Hash = Snapshot();
        Task<JsonElement> Read(string name) => ReadBoundedJsonAsync(Path.Combine(d9Ledger, name), Token);
        var claim = await Read("commission.claim");
        var historical = claim.GetProperty("binding");
        Assert.Equal(D9Consumed, CanonicalJson.Hash(historical).Value);
        Assert.Equal("AUTHORIZE V8 D9 ENVIRONMENTAL SUCCESSOR " + D9Consumed, Field(claim, "confirmation"));
        Assert.Equal(originalBinding.Digest(), CanonicalJson.Hash(historical.GetProperty("prior")).Value);
        Assert.Equal(d8LedgerHash, Field(historical, "priorLedgerSha256"));
        Assert.Equal(d8Hash, Field(historical, "failedReportSha256"));
        Assert.Equal(BoundedHash(d7Validation), Field(historical, "d7ValidationSha256"));
        Assert.Equal(BoundedHash(d7Preview), Field(historical, "d7PreviewSha256"));
        var effectivePins = historical.GetProperty("effectiveModelPins");
        Assert.Equal(CanonicalJson.Hash(D9ModelPins(originalBinding.Preparation.ModelPins)), CanonicalJson.Hash(effectivePins));
        var effective = originalBinding with { Preparation = originalBinding.Preparation with { ModelPins = effectivePins } };
        var package = await Read("positive.source.json");
        var diagnostic = await Read("positive.diagnostic.json");
        var sourcePath = Path.Combine(d9Ledger, "positive.source.json");
        Assert.Equal("SOURCE_CONTRACT_VIOLATIONS", Field(diagnostic, "disposition"));
        Assert.Equal(BoundedHash(sourcePath), Field(diagnostic, "packageSha256"));
        Assert.Equal("Succeeded", Field(await Read("positive.job-result"), "state"));
        var (reproduced, exit) = await RunBoundedDiagnosticAsync(pins, "diagnose", sourcePath, Field(diagnostic, "sourceSha256"), Token);
        Assert.Equal(2, exit);
        Assert.Equal(CanonicalJson.Hash(diagnostic), CanonicalJson.Hash(reproduced));
        var runHash = await ReadD11HistoricalRunAsync(package, effective, await Read("positive.admission"), await Read("positive.run"), Token);
        await RequireCommissioningModelsAsync(effectivePins, new ModelDefaults(), new OllamaModelCatalog(), Token);
        var binding = new D11Preparation(D11Version, D11Draft, commit, D10Accepted, d10Hash, D9Consumed, d9Hash,
            runHash, originalBinding.Preparation.PriorLedgerSha256, d8LedgerHash, prior.DiagnosticSha256,
            prior.PreflightSha256, originalBinding.Preparation.BinderPinsSha256, effectivePins.Clone(),
            BoundedScenarios.Select(scenario => ReviewD11Scenario(scenario, Field(effectivePins, "coder"))).ToArray(),
            1, 3, 2, 0, ["app.js", "index.html", "styles.css"]);
        Assert.Equal(d9Hash, Snapshot());
        Assert.Equal(d10Hash, BoundedHash(d10Path));
        Assert.Equal(d8Hash, BoundedHash(d8Report));
        Assert.Equal(d8LedgerHash, await ReadD8LedgerAsync(d8Ledger, originalBinding, BoundedHash(d7Validation),
            BoundedHash(d7Preview), Token));
        var result = new
        {
            commit,
            version = D11Version,
            phase = "Prepare",
            stage = "AwaitingScopedAdapterImplementation",
            passed = true,
            binding,
            bindingSha256 = binding.Digest(),
            historicalPromptEvidence = "Not recaptured; accepted lease and write hashes do not prove prompt bytes.",
            historicalSourceRevisionBytes = "Not recaptured; accepted write chain and final source recaptured.",
            cohortCommissioned = false,
            actualInferenceRequested = false,
            generatedSourceExecuted = false,
            executionEnabled = false,
            coverageApproved = false,
            runtimeQualified = false,
            productAccepted = false,
            generationAdmissionEnabled = false,
            correctiveAdmissionEnabled = false,
        };
        await using var output = new FileStream(report, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(output, result, CandidatePreparationJson, Token);
    }
}
