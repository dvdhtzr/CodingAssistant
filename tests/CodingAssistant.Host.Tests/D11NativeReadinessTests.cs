using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D11AcceptedIntegrationCommit = "68fe1345596bc7590d248b20aae4112661307960";

    private static string D11NativeReviewDigest(string scenario) => scenario switch
    {
        "positive" => "f58c17d59211c3fb1e81fc34eba8795089550375523b0a4acf03f627b84f3e8a",
        "negative-history-persistence" => "de81e6d8a60fc7cdfd0787561cd31420835289b7e25f969042c2ae69a0daf2e9",
        _ => throw new DomainException(ErrorCode.ApprovalMismatch),
    };

    private static string D11NativeReviewConfirmation(string scenario) => "REVIEW EVALUATION " + D11NativeReviewDigest(scenario);

    private static void RequireD11NativeReviewConfirmations(string[] confirmations)
    {
        if (confirmations.Length != 2 || !confirmations.ToHashSet(StringComparer.Ordinal)
                .SetEquals(D11RetainedIdentities.Select(item => D11NativeReviewConfirmation(item.Scenario))))
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }
    }

    [Fact]
    public void D11_native_review_authority_rejects_incomplete_duplicate_and_foreign_confirmations()
    {
        var exact = D11RetainedIdentities.Select(item => D11NativeReviewConfirmation(item.Scenario)).ToArray();
        RequireD11NativeReviewConfirmations(exact);
        Assert.Throws<DomainException>(() => RequireD11NativeReviewConfirmations([exact[0]]));
        Assert.Throws<DomainException>(() => RequireD11NativeReviewConfirmations([exact[0], exact[0]]));
        Assert.Throws<DomainException>(() => RequireD11NativeReviewConfirmations([exact[0], "REVIEW EVALUATION " + new string('a', 64)]));
    }

    private sealed record D11NativePreparationInput(D11RetainedCoverageInput Retained,
        D11NativeReviewCandidate[] Candidates, BehavioralAdvisoryView[] OriginalReviews,
        string QaLedgerSha256, string IntegrationLedgerSha256, string QaValidationSha256, string QaReportSha256,
        string IntegrationValidationSha256, string IntegrationReportSha256, string IntegrationBindingSha256);

    private static string D11IntegrationLedgerSnapshot(string directory)
    {
        var names = new[] { "integration.claim", "positive.native-review.json", "negative-history-persistence.native-review.json" };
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

    private static async Task<D11NativePreparationInput> ReadD11NativePreparationAsync(CancellationToken token)
    {
        var retained = await ReadD11RetainedCoverageAsync(token);
        var qa = Assert.Single(retained.Binding.Roles, item => item.Role == AgentRole.QaEngineer);
        var qaPath = Path.GetFullPath(D11Required("CA_V8_D11_QA_VALIDATION"));
        var qaHash = BoundedHash(qaPath);
        var qaValidation = await ReadValidationAsync(qaPath, token);
        Assert.Equal(D11AcceptedQaCommit, Field(qaValidation, "commit"));
        Assert.Equal(D11AcceptedQaBinding, Field(qaValidation, "bindingSha256"));
        Assert.Equal("Passed", Field(qaValidation, "status"));
        Assert.Equal("V8_D11_INDEPENDENT_QA_PASS", Field(qaValidation, "marker"));
        var qaReportPath = Field(qaValidation, "privateReview");
        var qaReportHash = BoundedHash(qaReportPath);
        Assert.Equal(Field(qaValidation, "reportSha256"), qaReportHash);
        var qaReport = await ReadBoundedJsonAsync(qaReportPath, token);
        Assert.Equal(D11AcceptedQaBinding, Field(qaReport, "bindingSha256"));
        Assert.Equal(retained.LedgerSha256, Field(qaReport, "ledgerSha256"));
        Assert.Equal("AwaitingExactDiscrepancyReviewAndCoverageIntegration", Field(qaReport, "stage"));
        Assert.True(qaReport.GetProperty("passed").GetBoolean());

        var integrationPath = Path.GetFullPath(D11Required("CA_V8_D11_INTEGRATION_VALIDATION"));
        var integrationHash = BoundedHash(integrationPath);
        var validation = await ReadValidationAsync(integrationPath, token);
        Assert.Equal(D11AcceptedIntegrationCommit, Field(validation, "commit"));
        Assert.Equal("Passed", Field(validation, "status"));
        Assert.Equal("V8_D11_COVERAGE_INTEGRATION_PASS", Field(validation, "marker"));
        var stages = validation.GetProperty("stages").EnumerateArray().ToArray();
        Assert.Equal(new[] { "format", "build", "discrepancy-authority-controls", "backend", "ef", "exact-retained-coverage-integration" },
            stages.Select(item => Field(item, "name")));
        Assert.All(stages, item => Assert.Equal(0, item.GetProperty("exitCode").GetInt32()));
        var reportPath = Field(validation, "privateReview");
        var reportHash = BoundedHash(reportPath);
        Assert.Equal(Field(validation, "reportSha256"), reportHash);
        var report = await ReadBoundedJsonAsync(reportPath, token);
        Assert.Equal(D11AcceptedIntegrationCommit, Field(report, "commit"));
        Assert.Equal(D11ConsumedCommission, Field(report, "commissionSha256"));
        Assert.Equal(D11AcceptedQaBinding, Field(report, "qaBindingSha256"));
        Assert.Equal("AwaitingSeparateExactNativeReviewApprovals", Field(report, "stage"));
        foreach (var flag in new[] { "passed", "snapshotControlsPassed", "coverageIntegrated", "restartReadbackPassed" })
        {
            Assert.True(report.GetProperty(flag).GetBoolean());
        }

        foreach (var flag in new[] { "actualInferenceRequested", "sourceRegenerated", "generatedSourceExecuted",
            "executionEnabled", "executionPlanPrepared", "actualConsentSupplied", "runtimeQualified", "productAccepted" })
        {
            Assert.False(report.GetProperty(flag).GetBoolean());
        }

        var hostDirectory = D11LiveLedgerPath() + "-host";
        var qaDirectory = hostDirectory + "-coverage";
        var integrationDirectory = hostDirectory + "-integration";
        var qaLedgerHash = D11QaLedgerSnapshot(qaDirectory);
        var integrationLedgerHash = D11IntegrationLedgerSnapshot(integrationDirectory);
        Assert.Equal(qaLedgerHash, Field(report, "qaLedgerSha256"));
        var qaClaim = await ReadBoundedJsonAsync(Path.Combine(qaDirectory, "coverage.claim"), token);
        Assert.Equal(D11AcceptedQaBinding, Field(qaClaim, "bindingSha256"));
        RequireD11MappingConfirmations(qaClaim.GetProperty("confirmations").Deserialize<string[]>(CandidatePreparationJson)!);
        var claim = await ReadBoundedJsonAsync(Path.Combine(integrationDirectory, "integration.claim"), token);
        var decisions = claim.GetProperty("confirmations").Deserialize<string[]>(CandidatePreparationJson)!;
        RequireD11Adjudications(decisions);
        var expectedBinding = CanonicalJson.Hash(new
        {
            Commit = D11AcceptedIntegrationCommit,
            Commission = D11ConsumedCommission,
            QaBinding = D11AcceptedQaBinding,
            retained.LedgerSha256,
            QaLedgerSha256 = qaLedgerHash,
            QaValidationSha256 = qaHash,
            QaReportSha256 = qaReportHash,
            Decisions = decisions.Order(StringComparer.Ordinal).ToArray(),
        }).Value;
        Assert.Equal(expectedBinding, Field(claim, "bindingSha256"));
        Assert.Equal(expectedBinding, Field(validation, "bindingSha256"));
        Assert.Equal(expectedBinding, Field(report, "bindingSha256"));

        var originalRows = qaReport.GetProperty("candidates").EnumerateArray().ToArray();
        var rows = report.GetProperty("candidates").EnumerateArray().ToArray();
        Assert.Equal(2, originalRows.Length);
        Assert.Equal(2, rows.Length);
        var candidates = new List<D11NativeReviewCandidate>();
        var originals = new List<BehavioralAdvisoryView>();
        foreach (var package in retained.Packages)
        {
            var originalRow = Assert.Single(originalRows, row => Field(row, "scenario") == package.Scenario);
            var original = originalRow.GetProperty("review").Deserialize<BehavioralAdvisoryView>(CandidatePreparationJson)!;
            RequireD11OriginalQa(package, original, qa);
            Assert.Equal(CanonicalJson.Hash(original),
                CanonicalJson.Hash(await ReadBoundedJsonAsync(Path.Combine(qaDirectory, package.Scenario + ".review.json"), token)));
            var row = Assert.Single(rows, item => Field(item, "scenario") == package.Scenario);
            var candidate = row.Deserialize<D11NativeReviewCandidate>(CandidatePreparationJson)!;
            Assert.Equal(CanonicalJson.Hash(candidate),
                CanonicalJson.Hash(await ReadBoundedJsonAsync(Path.Combine(integrationDirectory, package.Scenario + ".native-review.json"), token)));
            Assert.Equal(package.ProjectId, candidate.ProjectId);
            Assert.Equal(package.FinalRunId, candidate.RunId);
            Assert.Equal(package.ExpectedOutcome, candidate.ExpectedOutcome);
            Assert.Equal(package.DeliberateFailureCriteria, candidate.DeliberateFailureCriteria);
            Assert.Equal(D11RetainedIdentities.Single(item => item.Scenario == package.Scenario).ReviewSha256, candidate.PackageSha256);
            RequireD11ResolvedQa(original, candidate.Review);
            Assert.Equal(candidate.Review.Id, candidate.Authority.AdvisoryReviewId);
            Assert.Equal(package.Mapping.ApprovalSha256, candidate.Authority.MappingApprovalId);
            Assert.Equal(package.Scope.SourceFingerprint, candidate.Authority.SourceSha256);
            Assert.Equal(package.Scope.LineageSha256, candidate.Authority.LineageSha256);
            Assert.Equal(7, candidate.Authority.CriterionCount);
            Assert.Equal(CanonicalJson.Hash(candidate.Review.Criteria).Value, candidate.Authority.CriteriaEvidenceSha256);
            candidate.NativeIdentity.RequireValid();
            Assert.Equal(package.ProjectId, candidate.NativeIdentity.ProjectId);
            Assert.Equal(package.FinalRunId, candidate.NativeIdentity.RunId);
            Assert.Equal(candidate.Authority.AuthoritySha256, candidate.NativeIdentity.CoverageAuthoritySha256);
            Assert.Equal(package.ArchiveSha256, candidate.NativeIdentity.ArchiveSha256);
            Assert.Equal(package.ArchiveBindingSha256, candidate.NativeIdentity.ArchiveBindingSha256);
            Assert.Equal(D11NativeReviewDigest(package.Scenario), candidate.NativeIdentity.ReviewSha256);
            Assert.Equal(D11NativeReviewConfirmation(package.Scenario), candidate.NativeReviewConfirmation);
            originals.Add(original);
            candidates.Add(candidate);
        }

        Assert.Equal(14, originals.SelectMany(item => item.Criteria).Select(item => item.OriginalReceipt.LeaseId)
            .Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(qaHash, BoundedHash(qaPath));
        Assert.Equal(qaReportHash, BoundedHash(qaReportPath));
        Assert.Equal(integrationHash, BoundedHash(integrationPath));
        Assert.Equal(reportHash, BoundedHash(reportPath));
        return new(retained, candidates.ToArray(), originals.ToArray(), qaLedgerHash, integrationLedgerHash,
            qaHash, qaReportHash, integrationHash, reportHash, expectedBinding);
    }

    private static Task<NativeEvaluationPlanningSession> OpenD11NativeOwnerSessionAsync(IServiceProvider services,
        ModelDefaults defaults, D11NativePreparationInput input, D11NativeReviewCandidate candidate, CancellationToken token) =>
        NativeEvaluationPlanningSession.OpenAsync(services.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            services.GetRequiredService<IBehavioralContractInspector>(), defaults,
            services.GetRequiredService<INativeEvaluationPlanning>(), services.GetRequiredService<INativeEvaluationInspector>(),
            TimeProvider.System, ProjectId.Parse(candidate.ProjectId), candidate.RunId, candidate.Review.Id,
            input.Retained.Original.BinderPins, services.GetRequiredService<IBehavioralAssertionProjector>(), token);

    private static async Task<int> RequireD11NativeReadinessAsync(IServiceProvider services, ModelDefaults defaults,
        D11NativePreparationInput input, CancellationToken token, string? reconciledAttempt = null)
    {
        var retained = input.Retained;
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var advisory = services.GetRequiredService<BehavioralAdvisoryService>();
        foreach (var package in retained.Packages)
        {
            var project = ProjectId.Parse(package.ProjectId);
            var scenario = retained.Binding.Scoped.Preparation.Scenarios.Single(item => item.Scenario == package.Scenario);
            var current = await CaptureD11CandidateAsync(services, retained.Binding.Scoped, scenario, project, package.FinalRunId,
                token, D11ConsumedCommission, retained.Binding.Driver, requireExistingMapping: true, reconciledAttempt: reconciledAttempt);
            Assert.Equal(CanonicalJson.Hash(package), CanonicalJson.Hash(current));
            var candidate = input.Candidates.Single(item => item.Scenario == package.Scenario);
            var readback = await advisory.GetAsync(project, candidate.Review.Id, token);
            var original = input.OriginalReviews.Single(item => item.Id == readback.Id);
            RequireD11ResolvedQa(original, readback);
            Assert.Equal(CanonicalJson.Hash(candidate.Review), CanonicalJson.Hash(readback));
            using var session = await OpenD11NativeOwnerSessionAsync(services, defaults, input, candidate, token);
            Assert.Equal(candidate.NativeIdentity, session.Identity);
            await using var db = await contexts.CreateDbContextAsync(token);
            var job = await db.Jobs.AsNoTracking().SingleAsync(row => row.Id == JobId.Parse(original.Id), token);
            Assert.Equal(JobState.Succeeded, job.State);
            Assert.Equal(original.BindingSha256, job.BindingSha256);
            Assert.Equal<ProjectId?>(project, job.ProjectId);
            foreach (var criterion in original.Criteria)
            {
                var receipt = criterion.OriginalReceipt;
                var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(row =>
                    row.Id == receipt.LeaseId && row.ProjectId == project, token);
                Assert.Equal(AgentRole.QaEngineer, lease.Role);
                Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
                Assert.Equal(original.ModelDigest, lease.ModelDigest);
                Assert.Equal(receipt.ResponseSha256, lease.ResponseSha256);
                Assert.Equal(BehavioralReviewHandler.Reference(job.Id, original.BindingSha256, receipt.CriterionId), lease.ReferenceId);
            }
        }

        await using var countDb = await contexts.CreateDbContextAsync(token);
        var leases = await countDb.InferenceLeases.CountAsync(token);
        if (reconciledAttempt is null)
        {
            await RequireD11IntegrationClosedAsync(services, retained, leases, token);
        }

        Assert.Equal(2, await countDb.ActivityEvents.CountAsync(row => row.Kind == "BehavioralCoverageSealed", token));
        Assert.Equal(2, await countDb.ActivityEvents.CountAsync(row => row.Kind == "BehavioralDiscrepancyResolved", token));
        return leases;
    }

    // A plan made on a disposable snapshot must never be exported as owner execution
    // consent. The real owner session will allocate fresh IDs and recapture its plan.
    [Fact]
    public async Task D11_retained_native_qualification_plan_readiness_without_execution()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_D11_NATIVE_READINESS") != "1")
        {
            Assert.Skip("Explicit owner-local native readiness only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var commit = D11Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(Token);
        budget.CancelAfter(TimeSpan.FromHours(2));
        var token = budget.Token;
        var confirmations = JsonSerializer.Deserialize<string[]>(D11Required("CA_V8_D11_NATIVE_CONFIRMATIONS"), CandidatePreparationJson)!;
        RequireD11NativeReviewConfirmations(confirmations);
        var input = await ReadD11NativePreparationAsync(token);
        var retained = input.Retained;
        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        var qa = Assert.Single(retained.Binding.Roles, item => item.Role == AgentRole.QaEngineer);
        async Task RequireEnvironment()
        {
            Assert.Equal(CanonicalJson.Hash(input), CanonicalJson.Hash(await ReadD11NativePreparationAsync(token)));
            await RequireCommissioningModelsAsync(retained.Binding.Scoped.Preparation.ModelPins, defaults, catalog, token);
            Assert.Equal(retained.Binding.ServerVersion, await catalog.ReadAsync(token));
            Assert.Equal(defaults.Qa, qa.Model);
            Assert.Equal(qa.Digest, await catalog.DigestAsync(qa.Model, token));
            _ = NativeEvaluationBinderRequest.PrepareInspection(retained.Original.BinderPins);
        }

        void Register(IServiceCollection services)
        {
            services.AddSingleton(defaults);
            services.AddSingleton<IModelCatalog>(catalog);
            services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
        }

        var report = Path.GetFullPath(D11Required("CA_V8_D11_NATIVE_REPORT"));
        var workspace = Path.GetDirectoryName(report)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        var previous = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
        Assert.Null(previous);
        Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable,
            JsonSerializer.Serialize(retained.Original.BinderPins, CandidatePreparationJson));
        var stage = "Preflight";
        var passed = false;
        var results = new List<object>();
        var inspectorHash = Field(retained.Original.AdditionalPins, "inspector");
        var bridgeHash = Field(retained.Original.AdditionalPins, "transportBridge");
        var launchHash = BoundedHash(Path.Combine(retained.Original.BinderPins.RepositoryRoot, NativeQualificationLaunchPins.ScriptPath));
        var cleanupPins = retained.Original.AdditionalPins.GetProperty("cleanup").Deserialize<Dictionary<string, string>>(CandidatePreparationJson)!;
        var receipts = retained.Original.HistoricalReceiptNames;
        Assert.True(Sha256Hex.IsValid(Field(retained.Original.AdditionalPins, "launchBridge")));
        var readbackBinding = CanonicalJson.Hash(new
        {
            Commit = commit,
            Commission = D11ConsumedCommission,
            input.IntegrationBindingSha256,
            input.IntegrationValidationSha256,
            input.IntegrationReportSha256,
            input.IntegrationLedgerSha256,
            input.QaLedgerSha256,
            Confirmations = confirmations.Order(StringComparer.Ordinal).ToArray(),
            InspectorSha256 = inspectorHash,
            BridgeSha256 = bridgeHash,
            LaunchSha256 = launchHash,
            Cleanup = cleanupPins,
        }).Value;
        try
        {
            await RequireEnvironment();
            NativeCleanupObservationCoordinator.RequirePrivateJournalRoot();
            var copy = Path.Combine(workspace, "disposable-snapshot");
            var databaseHash = await CopyD11CoverageSnapshotAsync(copy, token);
            stage = "HistoricalAttemptExclusionReadback";
            var pilotPins = NativeEvaluationBinderRequest.PrepareInspection(retained.Original.BinderPins)
                .PreparePilotInspector(inspectorHash, bridgeHash, receipts);
            var historical = await PilotHistoricalInspector.InspectAsync(pilotPins, token);
            PilotQualificationEvidence.Validate(historical.Summary);
            var historicalAttempts = PilotHistoricalAttempts.ReadIds(historical.Summary);
            var disposableAttempts = new HashSet<string>(StringComparer.Ordinal);
            stage = "DisposableExactNativePlanPreparation";
            using (var snapshot = TestHost.Open(copy, qualificationServices: Register))
            {
                var services = snapshot.Services;
                var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                var leases = await RequireD11NativeReadinessAsync(services, defaults, input, token);
                foreach (var candidate in input.Candidates)
                {
                    stage = candidate.Scenario + ":DisposablePlan";
                    using var session = await OpenD11NativeOwnerSessionAsync(services, defaults, input, candidate, token);
                    Assert.Equal(candidate.NativeIdentity, session.Identity);
                    var confirmation = Assert.Single(confirmations, item => item == candidate.NativeReviewConfirmation);
                    var other = Assert.Single(confirmations, item => item != confirmation);
                    await session.ProbeQualificationOwnerAsync(inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token);
                    var staged = await session.StageAsync(session.Identity.ReviewSha256, HexId.New(), token);
                    await Assert.ThrowsAsync<DomainException>(() => session.AcknowledgeAsync(staged.Id, other, token));
                    var reviewed = await session.AcknowledgeAsync(staged.Id, confirmation, token);
                    Assert.Equal(NativeEvaluationReviewState.Reviewed, reviewed.State);
                    var proposal = await session.ProposeAsync(reviewed.Id, HexId.New(), token);
                    var attempt = HexId.New();
                    Assert.DoesNotContain(attempt, historicalAttempts);
                    Assert.True(disposableAttempts.Add(attempt));
                    var expected = candidate.Scenario == "positive" ? NativeQualificationExpectedOutcome.ChecksPassedNotVerified :
                        NativeQualificationExpectedOutcome.TestsFailed;
                    Assert.Equal(candidate.ExpectedOutcome, expected.ToString());
                    try
                    {
                        var admission = await session.PrepareAdmissionAsync(proposal.Id, HexId.New(), attempt,
                            inspectorHash, bridgeHash, receipts, token);
                        var plan = await session.PrepareExecutionQualificationPlanAsync(proposal.Id, admission.Id, attempt,
                            expected, inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token);
                        Assert.Equal(candidate.NativeIdentity, plan.Preflight.Identity);
                        Assert.Equal(expected, plan.Preflight.ExpectedOutcome);
                        Assert.False(plan.ProductionExecutionEnabled || plan.RuntimeQualified || plan.ProductAccepted);
                        Assert.True(Sha256Hex.IsValid(plan.ExecutionPlanSha256));
                        Assert.Equal(plan, await session.PrepareExecutionQualificationPlanAsync(proposal.Id, admission.Id, attempt,
                            expected, inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token));
                        Assert.Throws<DomainException>(() => plan.RequireExact(plan, confirmation));
                        Assert.Throws<DomainException>(() => plan.RequireExact(plan, null));
                        await using var db = await contexts.CreateDbContextAsync(token);
                        Assert.False(await db.NativeDispatchObligations.AnyAsync(token));
                        Assert.False((await db.NativePilotAttempts.SingleAsync(row => row.AttemptId == attempt, token)).CleanupPending);
                        // Intentionally omit the disposable execution confirmation and plan payload.
                        results.Add(new
                        {
                            candidate.Scenario,
                            candidate.ProjectId,
                            candidate.RunId,
                            candidate.ExpectedOutcome,
                            candidate.NativeIdentity,
                            candidate.NativeReviewConfirmation,
                            DisposablePlanSha256 = plan.ExecutionPlanSha256,
                            DisposablePlanReconstructed = true,
                            OwnerPipeProbePassed = true,
                            TransportProbePassed = true,
                            WrongConfirmationRefused = true,
                            RetainedIdentityAvailable = true,
                            ActualConsentSupplied = false,
                        });
                    }
                    finally
                    {
                        await session.RevokeProposalAsync(proposal.Id, CancellationToken.None);
                    }
                }

                await using var final = await contexts.CreateDbContextAsync(token);
                Assert.Equal(leases, await final.InferenceLeases.CountAsync(token));
                Assert.Equal(2, await final.NativeEvaluationReviews.CountAsync(token));
                Assert.Equal(2, await final.NativeExecutionProposals.CountAsync(token));
                Assert.Equal(2, await final.NativePilotAdmissions.CountAsync(token));
                stage = "DisposableAttemptLedgerReadback";
                var attempts = await final.NativePilotAttempts.AsNoTracking().ToArrayAsync(token);
                Assert.Equal(2, disposableAttempts.Count);
                Assert.Equal(historicalAttempts.Order(StringComparer.Ordinal),
                    attempts.Where(row => row.Historical).Select(row => row.AttemptId).Order(StringComparer.Ordinal));
                Assert.Equal(disposableAttempts.Order(StringComparer.Ordinal),
                    attempts.Where(row => !row.Historical).Select(row => row.AttemptId).Order(StringComparer.Ordinal));
                Assert.Equal(disposableAttempts.Order(StringComparer.Ordinal),
                    (await final.NativePilotAdmissions.AsNoTracking().Select(row => row.AttemptId).ToArrayAsync(token)).Order(StringComparer.Ordinal));
                Assert.Equal(historicalAttempts.Count + disposableAttempts.Count, attempts.Length);
                Assert.False(await final.NativeExecutionProposals.AnyAsync(row => row.State != NativeEvaluationProposalState.Revoked, token));
                Assert.False(await final.NativePilotAdmissions.AnyAsync(row => row.State != NativePilotAdmissionState.Revoked, token));
                Assert.False(await final.NativePilotAttempts.AnyAsync(row => row.CleanupPending, token));
                Assert.False(await final.NativeDispatchObligations.AnyAsync(token));
                Assert.False(await final.NativeCleanupReceipts.AnyAsync(token));
                Assert.False(await final.ActivityEvents.AnyAsync(row => row.ReferenceType == "NativeQualificationExecution", token));
            }

            stage = "UnchangedRetainedDatabaseReadback";
            Assert.Equal(databaseHash, BoundedHash(new SqliteDatabase(D11LiveLedgerPath() + "-host").FilePath));
            // A second fresh read-only snapshot proves both actual identities are still
            // available and that no rehearsal approval or reservation crossed the boundary.
            var readback = Path.Combine(workspace, "disposable-readback");
            Assert.Equal(databaseHash, await CopyD11CoverageSnapshotAsync(readback, token));
            using (var inspection = TestHost.Open(readback, qualificationServices: Register))
            {
                _ = await RequireD11NativeReadinessAsync(inspection.Services, defaults, input, token);
            }

            Assert.Equal(databaseHash, BoundedHash(new SqliteDatabase(D11LiveLedgerPath() + "-host").FilePath));
            await RequireEnvironment();
            Assert.Equal(2, results.Count);
            stage = "AwaitingSeparateLiveOwnerSession";
            passed = true;
        }
        finally
        {
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, previous);
            new BoundedCommissionLedger(workspace).WriteOnce(Path.GetFileName(report), new
            {
                commit,
                stage,
                passed,
                bindingSha256 = readbackBinding,
                commissionSha256 = D11ConsumedCommission,
                input.IntegrationBindingSha256,
                input.IntegrationValidationSha256,
                input.IntegrationReportSha256,
                input.IntegrationLedgerSha256,
                input.QaLedgerSha256,
                launchBridgeSha256 = launchHash,
                disposablePlanCount = results.Count,
                retainedIdentitiesAvailable = passed,
                readinessOnly = true,
                actualInferenceRequested = false,
                sourceRegenerated = false,
                generatedSourceExecuted = false,
                executionPlanPrepared = false,
                actualConsentSupplied = false,
                executionEnabled = false,
                runtimeQualified = false,
                productAccepted = false,
                candidates = results,
            });
        }
    }
}
