using System.Text.Json;
using CodingAssistant.Agents;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D11AcceptedCommission = "787022db76e2bd43a6f33db9042f6db9deef7950";
    private const string D11ConsumedCommission = "2244a76e0b42180f93c05a5142b7843aff9379b21523749918d9433471878ec6";

    private sealed record D11RetainedIdentity(string Scenario, string ProjectId, string RunId, string ReviewSha256,
        string MappingSha256, string ExpectedOutcome)
    {
        public string Confirmation => "APPROVE COVERAGE MAPPING " + MappingSha256;
    }

    private static readonly D11RetainedIdentity[] D11RetainedIdentities =
    [
        new("positive", "3dc44f97057cb29ae90d5f9674d18f84", "d506d15691e4767d1b81ad92ef5b2c92",
            "f3ae80f5b9d85d42ce3c833f93012464ec972785339ae8a70365f0d2924ea9f4",
            "e31502b8f22442339bace31a6ded88215e0f05f2879502874f21fc1197e2b358", "ChecksPassedNotVerified"),
        new("negative-history-persistence", "866847df3bf75140b02485f47b117495", "fd5dff9d62f80f4079c2be588648c555",
            "c5b71fbc341144f256b1c7fd4c055b75a9c0042cd5eda66f7ea939c743bd706d",
            "ee470366f90a60a6768e3e4a6ab367b434408b0baba08cf3a9d4f77fa9b50efd", "TestsFailed"),
    ];

    private static readonly string[] D11CoverageStages =
        ["format", "build", "retained-coverage-controls", "backend", "ef", "owner-read-only-retained-coverage"];

    private static void RequireD11MappingConfirmations(string[] confirmations)
    {
        if (confirmations.Length != 2 || !confirmations.ToHashSet(StringComparer.Ordinal)
                .SetEquals(D11RetainedIdentities.Select(item => item.Confirmation)))
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }
    }

    [Fact]
    public void D11_retained_coverage_refuses_partial_swapped_or_foreign_authority()
    {
        var confirmations = D11RetainedIdentities.Select(item => item.Confirmation).ToArray();
        RequireD11MappingConfirmations(confirmations);
        Assert.Throws<DomainException>(() => RequireD11MappingConfirmations([confirmations[0]]));
        Assert.Throws<DomainException>(() => RequireD11MappingConfirmations([confirmations[0], confirmations[0]]));
        Assert.Throws<DomainException>(() => RequireD11MappingConfirmations([confirmations[0], "APPROVE COVERAGE MAPPING " + new string('a', 64)]));
        Assert.Throws<DomainException>(() => RequireD11MappingConfirmations([confirmations[0], confirmations[1], confirmations[1]]));
    }

    private sealed record D11RetainedCoverageInput(D11LiveBinding Binding, ActualCandidateReviewPackage Original,
        D11CandidatePackage[] Packages, string LedgerSha256, string CommissionValidationSha256, string CommissionReportSha256,
        string PreviewValidationSha256, string PreviewReportSha256);

    private static string D11CoverageLedgerSnapshot(string directory)
    {
        var names = new List<string> { "commission.claim", "validated-preview.json" };
        foreach (var identity in D11RetainedIdentities)
        {
            var scenario = identity.Scenario;
            names.AddRange([scenario + ".admission", scenario + ".complete.json", scenario + ".dispatch",
                scenario + ".host-admission", scenario + ".job-result", scenario + ".review-package.json", scenario + ".run",
                scenario + "." + identity.RunId + ".diagnostic-receipt.json",
                scenario + "." + identity.RunId + ".diagnostic.json", scenario + "." + identity.RunId + ".source.json"]);
        }

        Assert.Equal(names.Order(StringComparer.Ordinal), Directory.EnumerateFileSystemEntries(directory)
            .Select(file => Path.GetFileName(file)!).Order(StringComparer.Ordinal));
        foreach (var name in names)
        {
            PrivateDataDirectory.ValidateFile(Path.Combine(directory, name));
        }

        return CanonicalJson.Hash(names.Order(StringComparer.Ordinal).Select(name => new
        {
            Name = name,
            Sha256 = BoundedHash(Path.Combine(directory, name)),
        }).ToArray()).Value;
    }

    private static async Task<D11RetainedCoverageInput> ReadD11RetainedCoverageAsync(CancellationToken token)
    {
        var directory = D11LiveLedgerPath();
        var hostDirectory = directory + "-host";
        var ledgerHash = D11CoverageLedgerSnapshot(directory);
        Task<JsonElement> Read(string name) => ReadBoundedJsonAsync(Path.Combine(directory, name), token);
        var claim = await Read("commission.claim");
        var binding = claim.GetProperty("binding").Deserialize<D11LiveBinding>(CandidatePreparationJson)!;
        Assert.Equal(D11AcceptedCommission, binding.Commit);
        Assert.Equal(D11AcceptedCommission, binding.Scoped.Commit);
        Assert.Equal(D11ConsumedCommission, binding.Digest());
        Assert.Equal(D11ConsumedCommission, CanonicalJson.Hash(claim.GetProperty("binding")).Value);
        Assert.Equal(binding.Confirmation(), Field(claim, "confirmation"));
        Assert.Equal(D11Draft, binding.Scoped.Preparation.DraftId);
        Assert.Equal(1, binding.Scoped.Preparation.MaximumInitialGenerationsPerScenario);
        Assert.Equal(0, binding.Scoped.Preparation.MaximumNegativeCorrectiveAdmissions);
        var reconstructed = await ReadD11ScopedBindingAsync(D11AcceptedCommission,
            D11Required("CA_V8_D11_PREPARATION_EVIDENCE"), D11Required("CA_V8_REPO"), token, requireUnconsumed: false);
        Assert.Equal(binding.Scoped.Digest(), reconstructed.Digest());

        var validatedPreview = await Read("validated-preview.json");
        var previewPath = Path.GetFullPath(D11Required("CA_V8_D11_RETAINED_PREVIEW_VALIDATION"));
        var previewHash = BoundedHash(previewPath);
        Assert.Equal(Field(validatedPreview, "validationSha256"), previewHash);
        var previewValidation = await ReadValidationAsync(previewPath, token);
        RequireModelFreeValidation(previewValidation, D11AcceptedCommission, "V8_D11_LIVE_ADAPTER_PASS", D11LiveValidationStages);
        var previewReportPath = Field(previewValidation, "privateReview");
        var previewReportHash = BoundedHash(previewReportPath);
        Assert.Equal(Field(validatedPreview, "previewSha256"), previewReportHash);
        Assert.Equal(Field(previewValidation, "previewSha256"), previewReportHash);
        var preview = await ReadBoundedJsonAsync(previewReportPath, token);
        RequireD11InertReport(preview);
        RequireD11LiveConfirmation(binding, preview.GetProperty("binding"), Field(preview, "bindingSha256"), Field(preview, "confirmation"));

        var validationPath = Path.GetFullPath(D11Required("CA_V8_D11_RETAINED_COMMISSION_VALIDATION"));
        var validationHash = BoundedHash(validationPath);
        var validation = await ReadValidationAsync(validationPath, token);
        Assert.Equal(D11AcceptedCommission, Field(validation, "commit"));
        Assert.Equal("Passed", Field(validation, "status"));
        Assert.Equal("Commission", Field(validation, "phase"));
        Assert.Equal("V8_D11_LIVE_SOURCE_ONLY_PASS", Field(validation, "marker"));
        Assert.Equal(D11ConsumedCommission, Field(validation, "bindingSha256"));
        var stages = validation.GetProperty("stages").EnumerateArray().ToArray();
        Assert.Equal(new[] { "format", "build", "exact-live-source-only-commission" }, stages.Select(stage => Field(stage, "name")));
        Assert.All(stages, stage => Assert.Equal(0, stage.GetProperty("exitCode").GetInt32()));
        var reportPath = Field(validation, "privateReview");
        var reportHash = BoundedHash(reportPath);
        var report = await ReadBoundedJsonAsync(reportPath, token);
        Assert.Equal(D11AcceptedCommission, Field(report, "commit"));
        Assert.Equal("Commission", Field(report, "phase"));
        Assert.Equal("AwaitingSeparateExactMappingApprovals", Field(report, "stage"));
        Assert.Equal(D11ConsumedCommission, Field(report, "bindingSha256"));
        Assert.Equal(directory, Field(report, "ledgerDirectory"));
        Assert.Equal(hostDirectory, Field(report, "hostDirectory"));
        Assert.True(report.GetProperty("passed").GetBoolean());
        Assert.True(report.GetProperty("cohortCommissioned").GetBoolean());
        Assert.True(report.GetProperty("actualInferenceRequested").GetBoolean());
        foreach (var flag in new[] { "generatedSourceExecuted", "executionEnabled", "coverageApproved", "runtimeQualified", "productAccepted" })
        {
            Assert.False(report.GetProperty(flag).GetBoolean());
        }

        var summaries = report.GetProperty("candidates").EnumerateArray().ToArray();
        Assert.Equal(2, summaries.Length);
        var packages = new List<D11CandidatePackage>();
        foreach (var identity in D11RetainedIdentities)
        {
            var scenario = identity.Scenario;
            var file = Path.Combine(directory, scenario + ".review-package.json");
            Assert.Equal(identity.ReviewSha256, BoundedHash(file));
            var package = (await Read(scenario + ".review-package.json")).Deserialize<D11CandidatePackage>(CandidatePreparationJson)!;
            Assert.Equal("v8-d11-final-source-review-v1", package.Version);
            Assert.Equal(identity.Scenario, package.Scenario);
            Assert.Equal(identity.ProjectId, package.ProjectId);
            Assert.Equal(identity.RunId, package.RootRunId);
            Assert.Equal(identity.RunId, package.FinalRunId);
            Assert.Equal(identity.ExpectedOutcome, package.ExpectedOutcome);
            Assert.Equal(D11ConsumedCommission, package.CommissionSha256);
            Assert.Equal(identity.MappingSha256, package.Mapping.ApprovalSha256);
            Assert.Equal(identity.Confirmation, package.Mapping.Confirmation);
            Assert.False(package.Mapping.CoverageAuthorized);
            Assert.True(package.Mapping.Preview.StaticSequencesMatch);
            Assert.Equal(7, package.Mapping.Criteria.Count);
            Assert.Equal(CanonicalJson.Hash(binding.Driver), CanonicalJson.Hash(package.Mapping.Binding.Driver));
            Assert.Single(package.Revisions);
            Assert.Equal(scenario == "positive" ? Array.Empty<string>() : new[] { "history:2", "history:3" }, package.DeliberateFailureCriteria);
            var summary = Assert.Single(summaries, item => Field(item, "scenario") == scenario);
            Assert.Equal(identity.ProjectId, Field(summary, "projectId"));
            Assert.Equal(identity.RunId, Field(summary, "rootRunId"));
            Assert.Equal(identity.RunId, Field(summary, "finalRunId"));
            Assert.Equal(identity.MappingSha256, Field(summary, "approvalSha256"));
            Assert.Equal(identity.Confirmation, Field(summary, "confirmation"));
            Assert.Equal(identity.ExpectedOutcome, Field(summary, "expectedOutcome"));
            Assert.Equal(file, Field(summary, "reviewFile"));
            var run = await Read(scenario + ".run");
            Assert.Equal(identity.ProjectId, Field(run, "projectId"));
            Assert.Equal(identity.RunId, Field(run, "runId"));
            var job = await Read(scenario + ".job-result");
            Assert.Equal("Succeeded", Field(job, "state"));
            Assert.Equal(JsonValueKind.Null, job.GetProperty("errorCode").ValueKind);
            var grant = (await Read(scenario + ".admission")).Deserialize<BoundedGenerationAdmission>(CandidatePreparationJson)!;
            Assert.Equal(D11ConsumedCommission, grant.CommissionBindingSha256);
            Assert.Equal(D11Draft, grant.DraftSha256);
            Assert.Equal(scenario, grant.Scenario);
            Assert.Equal(identity.ProjectId, grant.ProjectId);
            Assert.Equal(package.Scope.PlanSha256, grant.PlanSha256);
            Assert.Equal(CanonicalJson.Hash(new D7HostSlot(D11ConsumedCommission, grant.Digest(), identity.ProjectId, identity.RunId)),
                CanonicalJson.Hash(await Read(scenario + ".host-admission")));
            Assert.Equal(CanonicalJson.Hash(new D7JobSlot(D11ConsumedCommission, grant.Digest(), identity.ProjectId, identity.RunId, Field(run, "jobId"))),
                CanonicalJson.Hash(await Read(scenario + ".dispatch")));
            var prefix = scenario + "." + identity.RunId;
            var receipt = (await Read(prefix + ".diagnostic-receipt.json")).Deserialize<BoundedSourceDiagnosticReceipt>(CandidatePreparationJson)!;
            Assert.Equal(package.DiagnosticReceiptSha256, receipt.Digest());
            Assert.Equal(D11ConsumedCommission, receipt.CommissionBindingSha256);
            Assert.Equal(identity.ProjectId, receipt.ProjectId);
            Assert.Equal(identity.RunId, receipt.RunId);
            Assert.Equal(package.Scope.SourceFingerprint, receipt.SourceSha256);
            Assert.Equal(package.Scope.LineageSha256, receipt.LineageSha256);
            Assert.Equal(binding.Scoped.Preparation.DiagnosticSha256, receipt.DiagnosticSha256);
            Assert.Equal(receipt.PackageSha256, BoundedHash(Path.Combine(directory, prefix + ".source.json")));
            var diagnostic = await Read(prefix + ".diagnostic.json");
            Assert.Equal(receipt.ResultSha256, CanonicalJson.Hash(diagnostic).Value);
            RequireCleanBoundedDiagnostic(diagnostic, 0, receipt.SourceSha256, receipt.PackageSha256);
            var completion = await Read(scenario + ".complete.json");
            Assert.Equal(identity.ProjectId, Field(completion, "projectId"));
            Assert.Equal(identity.RunId, Field(completion, "runId"));
            Assert.Equal(receipt.Digest(), Field(completion, "receiptSha256"));
            Assert.Equal(receipt.PackageSha256, Field(completion, "packageSha256"));
            var source = await Read(prefix + ".source.json");
            Assert.Equal(CanonicalJson.Hash(package.Scope), CanonicalJson.Hash(source.GetProperty("scope")));
            Assert.Equal(CanonicalJson.Hash(package.SourceFiles), CanonicalJson.Hash(source.GetProperty("sourceFiles")));
            packages.Add(package);
        }

        var originalPath = Path.Combine(OriginalWorkspace, "positive.review.json");
        Assert.Equal(binding.OriginalCandidateSha256, BoundedHash(originalPath));
        var original = (await ReadBoundedJsonAsync(originalPath, token)).Deserialize<ActualCandidateReviewPackage>(CandidatePreparationJson)!;
        Assert.Equal(Path.GetFullPath(D11Required("CA_V8_REPO")), original.BinderPins.RepositoryRoot);
        _ = NativeEvaluationBinderRequest.PrepareInspection(original.BinderPins);
        EvaluationBinderPins.RequireFile(Path.Combine(original.BinderPins.RepositoryRoot, BoundedDiagnosticScript), binding.Scoped.Preparation.DiagnosticSha256);
        EvaluationBinderPins.RequireFile(Path.Combine(original.BinderPins.RepositoryRoot, BoundedPreflightScript), binding.Scoped.Preparation.PreflightSha256);
        Assert.Equal(ledgerHash, D11CoverageLedgerSnapshot(directory));
        Assert.Equal(validationHash, BoundedHash(validationPath));
        Assert.Equal(reportHash, BoundedHash(reportPath));
        Assert.Equal(previewHash, BoundedHash(previewPath));
        Assert.Equal(previewReportHash, BoundedHash(previewReportPath));
        return new(binding, original, packages.ToArray(), ledgerHash, validationHash, reportHash, previewHash, previewReportHash);
    }

    private static async Task RequireD11RetainedCandidatesAsync(IServiceProvider services, D11RetainedCoverageInput input,
        CancellationToken token)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        foreach (var package in input.Packages)
        {
            var project = ProjectId.Parse(package.ProjectId);
            var scenario = input.Binding.Scoped.Preparation.Scenarios.Single(item => item.Scenario == package.Scenario);
            var current = await CaptureD11CandidateAsync(services, input.Binding.Scoped, scenario, project, package.FinalRunId,
                token, D11ConsumedCommission, input.Binding.Driver);
            Assert.Equal(CanonicalJson.Hash(package), CanonicalJson.Hash(current));
            var run = await ReadBoundedJsonAsync(Path.Combine(D11LiveLedgerPath(), package.Scenario + ".run"), token);
            await using var db = await contexts.CreateDbContextAsync(token);
            var job = await db.Jobs.AsNoTracking().SingleAsync(row => row.Id == JobId.Parse(Field(run, "jobId")), token);
            Assert.Equal<JobId?>(job.Id, (await EfEngineeringVerificationReader.ReadAsync(db, project, package.FinalRunId, token)).State.Run.JobId);
            Assert.Equal(JobState.Succeeded, job.State);
            Assert.Equal<ProjectId?>(project, job.ProjectId);
            Assert.False(await db.Jobs.AnyAsync(row => row.ProjectId == project && row.Kind == BehavioralAdvisoryHandler.JobKind, token));
        }
    }

    private static async Task RequireD11CoverageNoExecutionAsync(IServiceProvider services, D11RetainedCoverageInput input, CancellationToken token)
    {
        await using var db = await services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token);
        Assert.False(await db.NativePilotAdmissions.AnyAsync(token));
        Assert.False(await db.NativeDispatchObligations.AnyAsync(token));
        Assert.False(await db.NativeCleanupReceipts.AnyAsync(token));
        foreach (var package in input.Packages)
        {
            var project = ProjectId.Parse(package.ProjectId);
            var source = await EfEngineeringVerificationReader.ReadAsync(db, project, package.FinalRunId, token);
            Assert.True(source.LatestSource);
            Assert.True(source.SourceDiagnosticCurrent);
            Assert.Equal(CanonicalJson.Hash(package.Scope), CanonicalJson.Hash(StaticWebVerificationScope.Preview(source)));
            Assert.Equal(CanonicalJson.Hash(package.SourceFiles), CanonicalJson.Hash(source.State.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray()));
            Assert.Equal(package.Revisions.Sum(item => item.Receipts.Count), await db.EngineeringSourceWrites.CountAsync(row => row.RunId == package.FinalRunId, token));
        }

        Assert.Equal(input.LedgerSha256, D11CoverageLedgerSnapshot(D11LiveLedgerPath()));
    }

    // Snapshot the authoritative database with an existing exclusive owner lock. Never
    // start the retained host for model-free validation, and never copy its WAL blindly.
    private static async Task<string> CopyD11CoverageSnapshotAsync(string copyDirectory, CancellationToken token)
    {
        var storage = new SqliteDatabase(D11LiveLedgerPath() + "-host");
        storage.ValidateFiles();
        var lockPath = Path.Combine(storage.Directory, NativeOwnerLease.FileName);
        PrivateDataDirectory.ValidateFile(lockPath);
        using var owner = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var before = BoundedHash(storage.FilePath);
        var readOnly = new SqliteConnectionStringBuilder(storage.ConnectionString) { Mode = SqliteOpenMode.ReadOnly };
        await using var source = new SqliteConnection(readOnly.ToString());
        await source.OpenAsync(token);
        var destination = new SqliteDatabase(copyDirectory);
        destination.EnsurePrivateStorage();
        await using var target = new SqliteConnection(destination.ConnectionString);
        await target.OpenAsync(token);
        source.BackupDatabase(target);
        Assert.Equal(before, BoundedHash(storage.FilePath));
        return before;
    }

    [Fact]
    public async Task D11_retained_coverage_prepare_or_exact_independent_qa()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_D11_RETAINED_COVERAGE") != "1")
        {
            Assert.Skip("Explicit owner-local retained coverage only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var phase = D11Required("CA_V8_D11_RETAINED_PHASE");
        Assert.Contains(phase, new[] { "Prepare", "Review" });
        var commit = D11Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(Token);
        budget.CancelAfter(TimeSpan.FromHours(2));
        var token = budget.Token;
        var confirmations = JsonSerializer.Deserialize<string[]>(D11Required("CA_V8_D11_MAPPING_CONFIRMATIONS"), CandidatePreparationJson)!;
        RequireD11MappingConfirmations(confirmations);
        var input = await ReadD11RetainedCoverageAsync(token);
        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        var qa = Assert.Single(input.Binding.Roles, item => item.Role == AgentRole.QaEngineer);
        var qaPin = qa with { Purpose = AgentPurpose.BehavioralContractReview };
        Assert.Equal(defaults.Qa, qa.Model);
        async Task RequireEnvironment(CancellationToken cancellation)
        {
            Assert.Equal(input.LedgerSha256, D11CoverageLedgerSnapshot(D11LiveLedgerPath()));
            Assert.Equal(input.CommissionValidationSha256, BoundedHash(D11Required("CA_V8_D11_RETAINED_COMMISSION_VALIDATION")));
            Assert.Equal(input.PreviewValidationSha256, BoundedHash(D11Required("CA_V8_D11_RETAINED_PREVIEW_VALIDATION")));
            var commission = await ReadValidationAsync(D11Required("CA_V8_D11_RETAINED_COMMISSION_VALIDATION"), cancellation);
            var preview = await ReadValidationAsync(D11Required("CA_V8_D11_RETAINED_PREVIEW_VALIDATION"), cancellation);
            Assert.Equal(input.CommissionReportSha256, BoundedHash(Field(commission, "privateReview")));
            Assert.Equal(input.PreviewReportSha256, BoundedHash(Field(preview, "privateReview")));
            await RequireCommissioningModelsAsync(input.Binding.Scoped.Preparation.ModelPins, defaults, catalog, cancellation);
            Assert.Equal(input.Binding.ServerVersion, await catalog.ReadAsync(cancellation));
            Assert.Equal(qa.Digest, await catalog.DigestAsync(qa.Model, cancellation));
            _ = NativeEvaluationBinderRequest.PrepareInspection(input.Original.BinderPins);
        }

        await RequireEnvironment(token);
        var report = Path.GetFullPath(D11Required("CA_V8_D11_RETAINED_REPORT"));
        var workspace = Path.GetDirectoryName(report)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        var previous = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
        Assert.Null(previous);
        Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable,
            JsonSerializer.Serialize(input.Original.BinderPins, CandidatePreparationJson));
        var hostDirectory = D11LiveLedgerPath() + "-host";
        var storage = new SqliteDatabase(hostDirectory);
        var results = new List<object>();
        var approvedCount = 0;
        var actualQaRequested = false;
        var stage = "Readback";
        var passed = false;
        var readbackSha256 = CanonicalJson.Hash(new
        {
            Commit = commit,
            Commission = D11ConsumedCommission,
            input.LedgerSha256,
            input.CommissionValidationSha256,
            input.CommissionReportSha256,
            input.PreviewValidationSha256,
            input.PreviewReportSha256,
            Confirmations = confirmations.Order(StringComparer.Ordinal).ToArray(),
            Qa = qaPin,
        }).Value;
        try
        {
            var copy = Path.Combine(workspace, "disposable-snapshot");
            var originalDatabaseHash = await CopyD11CoverageSnapshotAsync(copy, token);
            // Exercise the actual mapping store on a disposable copy with inference
            // categorically disabled. This does not approve mappings in the real host.
            using (var inspection = TestHost.Open(copy, qualificationServices: services =>
            {
                services.AddSingleton(defaults);
                services.AddSingleton<IModelCatalog>(catalog);
                services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
            }))
            {
                await RequireD11RetainedCandidatesAsync(inspection.Services, input, token);
                await RequireD11CoverageNoExecutionAsync(inspection.Services, input, token);
                var mappingStore = inspection.Services.GetRequiredService<IBehavioralMappingStore>();
                var first = input.Packages[0];
                await Assert.ThrowsAsync<DomainException>(() => mappingStore.ApproveAsync(ProjectId.Parse(first.ProjectId),
                    new(first.MappingRequest, input.Packages[1].Mapping.Confirmation), token));
                foreach (var package in input.Packages)
                {
                    var mapping = await mappingStore.ApproveAsync(ProjectId.Parse(package.ProjectId), new(package.MappingRequest,
                        Assert.Single(confirmations, value => value == package.Mapping.Confirmation)), token);
                    Assert.True(mapping.MappingApproved);
                    Assert.Equal(package.Mapping.ApprovalSha256, mapping.Id);
                    Assert.False(mapping.ExecutionEnabled || mapping.CoverageAuthorized);
                }

                await RequireD11CoverageNoExecutionAsync(inspection.Services, input, token);
            }

            Assert.Equal(originalDatabaseHash, BoundedHash(storage.FilePath));
            await RequireEnvironment(token);
            if (phase == "Prepare")
            {
                stage = "AwaitingOwnerLocalIndependentQA";
                passed = true;
                return;
            }

            // The exact accepted model-free report must bind this same commit, consumed
            // commission, retained files, approvals and QA model. It is not runtime consent.
            var acceptedPath = D11Required("CA_V8_D11_RETAINED_VALIDATION");
            var accepted = await ReadValidationAsync(acceptedPath, token);
            RequireModelFreeValidation(accepted, commit, "V8_D11_RETAINED_COVERAGE_PASS", D11CoverageStages);
            Assert.Equal(readbackSha256, Field(accepted, "bindingSha256"));
            var acceptedReportPath = Field(accepted, "privateReview");
            Assert.Equal(Field(accepted, "reportSha256"), BoundedHash(acceptedReportPath));
            var acceptedReport = await ReadBoundedJsonAsync(acceptedReportPath, token);
            Assert.Equal("AwaitingOwnerLocalIndependentQA", Field(acceptedReport, "stage"));
            Assert.Equal(readbackSha256, Field(acceptedReport, "bindingSha256"));
            Assert.True(acceptedReport.GetProperty("passed").GetBoolean());
            Assert.False(acceptedReport.GetProperty("actualQaRequested").GetBoolean());
            var active = (D11CandidatePackage?)null;
            IDbContextFactory<AppDbContext>? activeContexts = null;
            void Register(IServiceCollection services)
            {
                services.AddSingleton(defaults);
                services.AddSingleton<IModelCatalog>(catalog);
                services.AddSingleton<IChatClientFactory>(provider =>
                    new D11ActualClientFactory(provider.GetRequiredService<ILoggerFactory>(), [qaPin]));
                services.AddSingleton(provider => new D11PinnedInvoker(provider.GetRequiredService<AgentInvoker>(), [qaPin],
                    async (call, cancellation) =>
                    {
                        var candidate = active;
                        if (candidate is null || call.ProjectId.Value != candidate.ProjectId ||
                            call.SourceSha256 != candidate.Scope.SourceFingerprint || call.Policy != BehavioralReviewHandler.Policy ||
                            activeContexts is null || !call.ReferenceId.StartsWith("behavioral-review:", StringComparison.Ordinal))
                        {
                            throw new DomainException(ErrorCode.InvalidState);
                        }

                        await using var db = await activeContexts.CreateDbContextAsync(cancellation);
                        var admitted = await db.Jobs.AsNoTracking().SingleAsync(row => row.ProjectId == call.ProjectId &&
                            row.Kind == BehavioralAdvisoryHandler.JobKind, cancellation);
                        if (admitted.BindingSha256 is null || !candidate.Mapping.Criteria.Any(criterion =>
                            call.ReferenceId == BehavioralReviewHandler.Reference(admitted.Id, admitted.BindingSha256, criterion.CriterionId)))
                        {
                            throw new DomainException(ErrorCode.InvalidState);
                        }

                        await RequireEnvironment(cancellation);
                    }));
                services.AddSingleton<IAgentInvoker>(provider => provider.GetRequiredService<D11PinnedInvoker>());
                services.AddSingleton<IReceiptBoundAgentInvoker>(provider => provider.GetRequiredService<D11PinnedInvoker>());
            }

            // One way review-attempt record, separate from the original generation ledger.
            // If interrupted, read the existing advisory jobs; never replay generation or
            // replace an interrupted review to seek a more favorable verdict.
            var reviewDirectory = hostDirectory + "-coverage";
            var writer = new BoundedCommissionLedger(reviewDirectory);
            Assert.False(writer.Consumed);
            writer.WriteOnce("coverage.claim", new { BindingSha256 = readbackSha256, Confirmations = confirmations });
            using var local = TestHost.Open(hostDirectory, retainDataDirectory: true, qualificationServices: Register);
            var services = local.Services;
            await RequireD11RetainedCandidatesAsync(services, input, token);
            await RequireD11CoverageNoExecutionAsync(services, input, token);
            var mappings = services.GetRequiredService<IBehavioralMappingStore>();
            var advisory = services.GetRequiredService<BehavioralAdvisoryService>();
            var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            activeContexts = contexts;
            foreach (var package in input.Packages)
            {
                var project = ProjectId.Parse(package.ProjectId);
                stage = package.Scenario + ":MappingApproval";
                await RequireEnvironment(token);
                var approved = await mappings.ApproveAsync(project, new(package.MappingRequest,
                    Assert.Single(confirmations, value => value == package.Mapping.Confirmation)), token);
                Assert.True(approved.MappingApproved);
                Assert.Equal(package.Mapping.ApprovalSha256, approved.Id);
                writer.WriteOnce(package.Scenario + ".mapping.json", approved);
                approvedCount++;
                stage = package.Scenario + ":IndependentQA";
                active = package;
                actualQaRequested = true;
                var started = await advisory.StartAsync(project, approved.Id, token);
                Assert.True(started.Created);
                writer.WriteOnce(package.Scenario + ".advisory.json", started);
                var completed = await services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(started.Id), token);
                active = null;
                writer.WriteOnce(package.Scenario + ".job-result.json", new { State = completed.State.ToString(), completed.ErrorCode });
                Assert.Equal(JobState.Succeeded, completed.State);
                var review = await advisory.GetAsync(project, started.Id, token);
                Assert.True(review.Current);
                Assert.Equal(approved.Id, review.MappingApprovalId);
                Assert.Equal(qa.Model, review.Model);
                Assert.Equal(qa.Digest, review.ModelDigest);
                Assert.Equal(7, review.Criteria.Count);
                Assert.Equal(7, review.Criteria.Select(item => item.OriginalReceipt.LeaseId).Distinct().Count());
                await using (var db = await contexts.CreateDbContextAsync(token))
                {
                    foreach (var criterion in review.Criteria)
                    {
                        var receipt = criterion.OriginalReceipt;
                        var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(row =>
                            row.Id == receipt.LeaseId && row.ProjectId == project, token);
                        Assert.Equal(AgentRole.QaEngineer, lease.Role);
                        Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
                        Assert.Equal(qa.Digest, lease.ModelDigest);
                        Assert.Equal(receipt.ResponseSha256, lease.ResponseSha256);
                    }
                }

                writer.WriteOnce(package.Scenario + ".review.json", review);
                results.Add(new { package.Scenario, package.ProjectId, package.FinalRunId, Review = review });
                await RequireD11CoverageNoExecutionAsync(services, input, token);
            }

            await RequireEnvironment(token);
            // Deliberately stop before sealing coverage or creating a native preview.
            // Owner decisions must address the original real QA receipts, not rewrite them.
            stage = "AwaitingExactDiscrepancyReviewAndCoverageIntegration";
            passed = true;
        }
        finally
        {
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, previous);
            new BoundedCommissionLedger(workspace).WriteOnce(Path.GetFileName(report), new
            {
                commit,
                phase,
                stage,
                passed,
                bindingSha256 = readbackSha256,
                commissionSha256 = D11ConsumedCommission,
                input.LedgerSha256,
                actualQaRequested,
                mappingApproved = approvedCount == 2,
                mappingApprovalCount = approvedCount,
                sourceRegenerated = false,
                generatedSourceExecuted = false,
                executionEnabled = false,
                coverageAuthorized = false,
                runtimeQualified = false,
                productAccepted = false,
                candidates = results,
            });
        }
    }
}
