using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Execution;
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
    private const string D11AcceptedReadinessCommit = "07d6f59c338871b622f0db2e8036f8f45cc06d44";

    private static string D11PositiveOwnerDirectory() => D11LiveLedgerPath() + "-host-native-positive";

    private static void RequireD11LivePlanConsent(NativeQualificationExecutionPlan plan, string? confirmation) =>
        plan.RequireExact(plan, confirmation);

    // No matching execution confirmation is supplied by the validation phase or by
    // a test fixture. The only executable path is a separate one-shot human input
    // while the same live session retains its exclusive native lease.
    [Fact]
    public async Task D11_positive_owner_session_prepare_or_exact_human_execution()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_D11_POSITIVE_OWNER") != "1")
        {
            Assert.Skip("Explicit owner-local D11 positive owner session only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var phase = D11Required("CA_V8_D11_POSITIVE_PHASE");
        Assert.Contains(phase, new[] { "Prepare", "Live" });
        var commit = D11Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(Token);
        budget.CancelAfter(TimeSpan.FromHours(2));
        var token = budget.Token;
        var confirmations = JsonSerializer.Deserialize<string[]>(D11Required("CA_V8_D11_NATIVE_CONFIRMATIONS"), CandidatePreparationJson)!;
        RequireD11NativeReviewConfirmations(confirmations);
        var input = await ReadD11NativePreparationAsync(token);
        var retained = input.Retained;
        var positive = Assert.Single(input.Candidates, item => item.Scenario == "positive");
        var negative = Assert.Single(input.Candidates, item => item.Scenario == "negative-history-persistence");
        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        var qa = Assert.Single(retained.Binding.Roles, item => item.Role == AgentRole.QaEngineer);
        var inspectorHash = Field(retained.Original.AdditionalPins, "inspector");
        var bridgeHash = Field(retained.Original.AdditionalPins, "transportBridge");
        var launchHash = BoundedHash(Path.Combine(retained.Original.BinderPins.RepositoryRoot, NativeQualificationLaunchPins.ScriptPath));
        var cleanupPins = retained.Original.AdditionalPins.GetProperty("cleanup").Deserialize<Dictionary<string, string>>(CandidatePreparationJson)!;
        var receipts = retained.Original.HistoricalReceiptNames;

        var readinessPath = Path.GetFullPath(D11Required("CA_V8_D11_READINESS_VALIDATION"));
        var readinessHash = BoundedHash(readinessPath);
        var readiness = await ReadValidationAsync(readinessPath, token);
        Assert.Equal(D11AcceptedReadinessCommit, Field(readiness, "commit"));
        Assert.Equal("Passed", Field(readiness, "status"));
        Assert.Equal("V8_D11_NATIVE_READINESS_PASS", Field(readiness, "marker"));
        var stages = readiness.GetProperty("stages").EnumerateArray().ToArray();
        Assert.Equal(new[] { "format", "build", "native-review-authority-controls", "backend", "ef", "owner-local-disposable-native-readiness" },
            stages.Select(item => Field(item, "name")));
        Assert.All(stages, item => Assert.Equal(0, item.GetProperty("exitCode").GetInt32()));
        var readinessReportPath = Field(readiness, "privateReview");
        var readinessReportHash = BoundedHash(readinessReportPath);
        Assert.Equal(Field(readiness, "reportSha256"), readinessReportHash);
        var ready = await ReadBoundedJsonAsync(readinessReportPath, token);
        Assert.Equal(D11AcceptedReadinessCommit, Field(ready, "commit"));
        Assert.Equal("AwaitingSeparateLiveOwnerSession", Field(ready, "stage"));
        Assert.Equal(D11ConsumedCommission, Field(ready, "commissionSha256"));
        Assert.Equal(input.IntegrationBindingSha256, Field(ready, "integrationBindingSha256"));
        Assert.Equal(input.IntegrationValidationSha256, Field(ready, "integrationValidationSha256"));
        Assert.Equal(input.IntegrationReportSha256, Field(ready, "integrationReportSha256"));
        Assert.Equal(input.IntegrationLedgerSha256, Field(ready, "integrationLedgerSha256"));
        Assert.Equal(input.QaLedgerSha256, Field(ready, "qaLedgerSha256"));
        Assert.Equal(launchHash, Field(ready, "launchBridgeSha256"));
        Assert.Equal(2, ready.GetProperty("disposablePlanCount").GetInt32());
        foreach (var flag in new[] { "passed", "retainedIdentitiesAvailable", "readinessOnly" })
        {
            Assert.True(ready.GetProperty(flag).GetBoolean());
        }

        foreach (var flag in new[] { "actualInferenceRequested", "sourceRegenerated", "generatedSourceExecuted",
            "executionPlanPrepared", "actualConsentSupplied", "executionEnabled", "runtimeQualified", "productAccepted" })
        {
            Assert.False(ready.GetProperty(flag).GetBoolean());
        }

        var readyBinding = CanonicalJson.Hash(new
        {
            Commit = D11AcceptedReadinessCommit,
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
        Assert.Equal(readyBinding, Field(readiness, "bindingSha256"));
        Assert.Equal(readyBinding, Field(ready, "bindingSha256"));
        var rows = ready.GetProperty("candidates").EnumerateArray().ToArray();
        Assert.Equal(2, rows.Length);
        var disposableDigests = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in input.Candidates)
        {
            var row = Assert.Single(rows, item => Field(item, "scenario") == candidate.Scenario);
            Assert.Equal(candidate.ProjectId, Field(row, "projectId"));
            Assert.Equal(candidate.RunId, Field(row, "runId"));
            Assert.Equal(candidate.ExpectedOutcome, Field(row, "expectedOutcome"));
            Assert.Equal(candidate.NativeReviewConfirmation, Field(row, "nativeReviewConfirmation"));
            Assert.Equal(candidate.NativeIdentity, row.GetProperty("nativeIdentity").Deserialize<NativeEvaluationIdentity>(CandidatePreparationJson));
            foreach (var flag in new[] { "disposablePlanReconstructed", "ownerPipeProbePassed", "transportProbePassed",
                "wrongConfirmationRefused", "retainedIdentityAvailable" })
            {
                Assert.True(row.GetProperty(flag).GetBoolean());
            }

            Assert.False(row.GetProperty("actualConsentSupplied").GetBoolean());
            var digest = Field(row, "disposablePlanSha256");
            Assert.True(Sha256Hex.IsValid(digest));
            Assert.True(disposableDigests.Add(digest));
        }

        var binding = CanonicalJson.Hash(new
        {
            Commit = commit,
            Commission = D11ConsumedCommission,
            ReadyBinding = readyBinding,
            ReadinessValidationSha256 = readinessHash,
            ReadinessReportSha256 = readinessReportHash,
            input.IntegrationBindingSha256,
            input.IntegrationLedgerSha256,
            input.QaLedgerSha256,
            Positive = positive.NativeIdentity,
            Negative = negative.NativeIdentity,
            LaunchSha256 = launchHash,
        }).Value;
        var ledger = new BoundedCommissionLedger(D11PositiveOwnerDirectory());
        Assert.False(ledger.Consumed);
        var report = Path.GetFullPath(D11Required("CA_V8_D11_POSITIVE_REPORT"));
        var workspace = Path.GetDirectoryName(report)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        var consentFile = report + ".owner-consent";
        Assert.False(File.Exists(consentFile));
        var facts = new Dictionary<string, object?>
        {
            ["commit"] = commit,
            ["phase"] = phase,
            ["stage"] = "Readback",
            ["passed"] = false,
            ["bindingSha256"] = binding,
            ["readinessBindingSha256"] = readyBinding,
            ["readinessValidationSha256"] = readinessHash,
            ["readinessReportSha256"] = readinessReportHash,
            ["commissionSha256"] = D11ConsumedCommission,
            ["scenario"] = positive.Scenario,
            ["nativeIdentity"] = positive.NativeIdentity,
            ["negativeNativeIdentity"] = negative.NativeIdentity,
            ["nativeReviewConfirmation"] = positive.NativeReviewConfirmation,
            ["ownerPipeProbePassed"] = false,
            ["retainedIdentitiesAvailable"] = false,
            ["actualInferenceRequested"] = false,
            ["sourceRegenerated"] = false,
            ["executionPlanPrepared"] = false,
            ["actualConsentSupplied"] = false,
            ["generatedSourceExecuted"] = false,
            ["executionEnabled"] = false,
            ["runtimeQualified"] = false,
            ["productAccepted"] = false,
        };

        async Task SaveAsync()
        {
            await File.WriteAllTextAsync(report + ".tmp", JsonSerializer.Serialize(facts, CandidatePreparationJson), CancellationToken.None);
            File.Move(report + ".tmp", report, overwrite: true);
            PrivateDataDirectory.ValidateFile(report);
        }

        async Task RequireEnvironment()
        {
            Assert.Equal(CanonicalJson.Hash(input), CanonicalJson.Hash(await ReadD11NativePreparationAsync(token)));
            Assert.Equal(readinessHash, BoundedHash(readinessPath));
            Assert.Equal(readinessReportHash, BoundedHash(readinessReportPath));
            Assert.Equal(launchHash, BoundedHash(Path.Combine(retained.Original.BinderPins.RepositoryRoot, NativeQualificationLaunchPins.ScriptPath)));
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

        var previous = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
        Assert.Null(previous);
        Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable,
            JsonSerializer.Serialize(retained.Original.BinderPins, CandidatePreparationJson));
        try
        {
            await SaveAsync();
            await RequireEnvironment();
            NativeCleanupObservationCoordinator.RequirePrivateJournalRoot();
            var copy = Path.Combine(workspace, "disposable-snapshot");
            var databaseHash = await CopyD11CoverageSnapshotAsync(copy, token);
            int leases;
            using (var snapshot = TestHost.Open(copy, qualificationServices: Register))
            {
                leases = await RequireD11NativeReadinessAsync(snapshot.Services, defaults, input, token);
                using var probe = await OpenD11NativeOwnerSessionAsync(snapshot.Services, defaults, input, positive, token);
                Assert.Equal(positive.NativeIdentity, probe.Identity);
                await probe.ProbeQualificationOwnerAsync(inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token);
            }

            Assert.Equal(databaseHash, BoundedHash(new SqliteDatabase(D11LiveLedgerPath() + "-host").FilePath));
            Assert.False(ledger.Consumed);
            facts["ownerPipeProbePassed"] = true;
            facts["retainedIdentitiesAvailable"] = true;
            await RequireEnvironment();
            if (phase == "Prepare")
            {
                facts["stage"] = "AwaitingExplicitLivePositiveOwnerSession";
                facts["passed"] = true;
                return;
            }

            var validatedPath = D11Required("CA_V8_D11_POSITIVE_PREPARED_VALIDATION");
            var validatedHash = BoundedHash(validatedPath);
            var validated = await ReadValidationAsync(validatedPath, token);
            Assert.Equal(commit, Field(validated, "commit"));
            Assert.Equal("Prepare", Field(validated, "phase"));
            Assert.Equal("Passed", Field(validated, "status"));
            Assert.Equal("V8_D11_POSITIVE_OWNER_PREPARATION_PASS", Field(validated, "marker"));
            Assert.Equal(binding, Field(validated, "bindingSha256"));
            var validationStages = validated.GetProperty("stages").EnumerateArray().ToArray();
            Assert.Equal(new[] { "format", "build", "backend", "ef", "positive-owner-preparation" },
                validationStages.Select(item => Field(item, "name")));
            Assert.All(validationStages, item => Assert.Equal(0, item.GetProperty("exitCode").GetInt32()));
            var validatedReportPath = Field(validated, "privateReview");
            var validatedReportHash = BoundedHash(validatedReportPath);
            Assert.Equal(Field(validated, "reportSha256"), validatedReportHash);
            var prepared = await ReadBoundedJsonAsync(validatedReportPath, token);
            Assert.Equal(binding, Field(prepared, "bindingSha256"));
            Assert.Equal("AwaitingExplicitLivePositiveOwnerSession", Field(prepared, "stage"));
            Assert.True(prepared.GetProperty("passed").GetBoolean());
            Assert.True(prepared.GetProperty("retainedIdentitiesAvailable").GetBoolean());
            Assert.True(prepared.GetProperty("ownerPipeProbePassed").GetBoolean());
            foreach (var flag in new[] { "actualInferenceRequested", "sourceRegenerated", "generatedSourceExecuted",
                "executionPlanPrepared", "actualConsentSupplied", "executionEnabled", "runtimeQualified", "productAccepted" })
            {
                Assert.False(prepared.GetProperty(flag).GetBoolean());
            }

            Assert.False(File.Exists(consentFile));
            Assert.False(ledger.Consumed);
            ledger.WriteOnce("owner-session.claim", new
            {
                BindingSha256 = binding,
                PositiveReview = positive.NativeReviewConfirmation,
                ValidationSha256 = validatedHash,
                ReportSha256 = validatedReportHash,
            });
            facts["stage"] = "RetainedNativeReadback";
            await SaveAsync();
            using var local = TestHost.Open(D11LiveLedgerPath() + "-host", retainDataDirectory: true, qualificationServices: Register);
            var services = local.Services;
            Assert.Equal(leases, await RequireD11NativeReadinessAsync(services, defaults, input, token));
            var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            using var session = await OpenD11NativeOwnerSessionAsync(services, defaults, input, positive, token);
            Assert.Equal(positive.NativeIdentity, session.Identity);
            await session.ProbeQualificationOwnerAsync(inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token);
            facts["stage"] = "ExactNativeReview";
            await SaveAsync();
            var staged = await session.StageAsync(session.Identity.ReviewSha256, HexId.New(), token);
            var reviewed = await session.AcknowledgeAsync(staged.Id,
                Assert.Single(confirmations, item => item == positive.NativeReviewConfirmation), token);
            Assert.Equal(NativeEvaluationReviewState.Reviewed, reviewed.State);
            var proposal = await session.ProposeAsync(reviewed.Id, HexId.New(), token);
            try
            {
                facts["stage"] = "ExactLivePlanPreparation";
                await SaveAsync();
                var attempt = HexId.New();
                var admission = await session.PrepareAdmissionAsync(proposal.Id, HexId.New(), attempt, inspectorHash, bridgeHash, receipts, token);
                var plan = await session.PrepareExecutionQualificationPlanAsync(proposal.Id, admission.Id, attempt,
                    NativeQualificationExpectedOutcome.ChecksPassedNotVerified, inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token);
                Assert.Equal(positive.NativeIdentity, plan.Preflight.Identity);
                Assert.False(plan.ProductionExecutionEnabled || plan.RuntimeQualified || plan.ProductAccepted);
                Assert.DoesNotContain(plan.ExecutionPlanSha256, disposableDigests);
                Assert.Equal(plan, await session.PrepareExecutionQualificationPlanAsync(proposal.Id, admission.Id, attempt,
                    plan.Preflight.ExpectedOutcome, inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token));
                Assert.Throws<DomainException>(() => RequireD11LivePlanConsent(plan, positive.NativeReviewConfirmation));
                Assert.Throws<DomainException>(() => RequireD11LivePlanConsent(plan, null));
                await using (var db = await contexts.CreateDbContextAsync(token))
                {
                    Assert.False(await db.NativeDispatchObligations.AnyAsync(token));
                    Assert.False(await db.NativePilotAttempts.AnyAsync(row => row.CleanupPending, token));
                    Assert.False(await db.ActivityEvents.AnyAsync(row => row.ReferenceType == "NativeQualificationExecution", token));
                    Assert.Equal(1, await db.NativeEvaluationReviews.CountAsync(token));
                }

                ledger.WriteOnce("prepared-plan.json", plan);
                facts["retainedIdentitiesAvailable"] = false;
                facts["executionPlanPrepared"] = true;
                facts["executionPlan"] = plan;
                facts["stage"] = "AwaitingExactOwnerAuthorization";
                using var approvalDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                approvalDeadline.CancelAfter(TimeSpan.FromMinutes(20));
                facts["authorizationDeadlineUtc"] = DateTimeOffset.UtcNow.AddMinutes(20);
                Assert.False(File.Exists(consentFile));
                await SaveAsync();
                string confirmation;
                try
                {
                    while (!File.Exists(consentFile))
                    {
                        await Task.Delay(500, approvalDeadline.Token);
                    }

                    PrivateDataDirectory.ValidateFile(consentFile);
                    Assert.InRange(new FileInfo(consentFile).Length, 1L, 512L);
                    confirmation = await File.ReadAllTextAsync(consentFile, approvalDeadline.Token);
                    File.Delete(consentFile);
                    approvalDeadline.Token.ThrowIfCancellationRequested();
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    facts["stage"] = "AuthorizationTimedOut";
                    return;
                }

                if (confirmation == "CANCEL")
                {
                    facts["stage"] = "OwnerCancelled";
                    return;
                }

                RequireD11LivePlanConsent(plan, confirmation);
                await RequireEnvironment();
                Assert.Equal(validatedHash, BoundedHash(validatedPath));
                Assert.Equal(validatedReportHash, BoundedHash(validatedReportPath));
                approvalDeadline.Token.ThrowIfCancellationRequested();
                ledger.WriteOnce("human-consent.json", new { PlanSha256 = plan.ExecutionPlanSha256, ConfirmationSha256 = Sha256Hex.Of(confirmation).Value });
                facts["actualConsentSupplied"] = true;
                facts["generatedSourceExecuted"] = null;
                facts["stage"] = "AuthorizedQualificationAttempt";
                await SaveAsync();
                var result = await session.ExecuteQualificationAsync(plan, confirmation, inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token);
                ledger.WriteOnce("execution-result.json", result);
                facts["executionResult"] = result;
                facts["generatedSourceExecuted"] = result.Observation.Completed > 0;
                facts["stage"] = "IndependentCleanupReadback";
                await SaveAsync();
                await using (var db = await contexts.CreateDbContextAsync(token))
                {
                    var cleanup = await db.NativeCleanupReceipts.AsNoTracking().SingleAsync(row => row.AttemptId == attempt, token);
                    var obligation = await db.NativeDispatchObligations.AsNoTracking().SingleAsync(row => row.AttemptId == attempt, token);
                    cleanup.RequireIntact(obligation);
                    Assert.Equal(result.CleanupReceiptSha256, cleanup.ReceiptSha256);
                    Assert.Equal(result.Observation.JournalSha256, cleanup.JournalSha256);
                    Assert.False(await db.NativePilotAttempts.AnyAsync(row => row.CleanupPending, token));
                    Assert.Equal(leases, await db.InferenceLeases.CountAsync(token));
                    Assert.Equal(1, await db.NativeEvaluationReviews.CountAsync(token));
                    Assert.Equal(1, await db.NativeExecutionProposals.CountAsync(token));
                    Assert.Equal(1, await db.NativePilotAdmissions.CountAsync(token));
                    Assert.Equal(1, await db.ActivityEvents.CountAsync(row => row.ReferenceType == "NativeQualificationExecution", token));
                    foreach (var package in retained.Packages)
                    {
                        var project = ProjectId.Parse(package.ProjectId);
                        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, package.FinalRunId, token);
                        Assert.True(source.LatestSource);
                        Assert.True(source.SourceDiagnosticCurrent);
                        Assert.Equal(package.Scope.SourceFingerprint, source.State.SourceFingerprint());
                        Assert.Equal(package.Scope.LineageSha256, source.LineageSha256);
                        Assert.Equal(CanonicalJson.Hash(package.SourceFiles),
                            CanonicalJson.Hash(source.State.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray()));
                    }
                }

                Assert.True(result.ExpectedOutcomeObserved);
                Assert.Equal("CHECKS_PASSED_NOT_VERIFIED", result.Observation.Status);
                Assert.Equal(7, result.Observation.Passed);
                Assert.Equal(7, result.Observation.Completed);
                Assert.Equal(7, result.Observation.Required);
                await RequireEnvironment();
                facts["negativeIdentityAvailable"] = true;
                facts["stage"] = "Complete";
                facts["passed"] = true;
            }
            finally
            {
                await session.RevokeProposalAsync(proposal.Id, CancellationToken.None);
            }
        }
        catch (Exception error)
        {
            facts["failureType"] = error.GetType().FullName;
            if (error is DomainException domain)
            {
                facts["failureCode"] = domain.Error.Code;
            }

            facts["passed"] = false;
            throw;
        }
        finally
        {
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, previous);
            await SaveAsync();
            if (phase == "Live" && ledger.Consumed)
            {
                ledger.WriteOnce("terminal.json", facts);
            }
        }
    }
}
