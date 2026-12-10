using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D12FailedCommit = "babaf839c0c0a2ea55acb16dee5bfe7f7ace2bfb";
    private const string D12FailedAttempt = "b9f9979c7b0a96e431704b131cfab510";
    private const string D12FailedPlan = "df07a264c18ffdb4158daa31fdb4f216d54ece977a82759ab4aa3cc246410212";
    private const string D12FailedBinding = "53533ebf62dfb5de577945869fa5003cc86a1521b63160865b3048df628d146f";
    private const string D12CleanupHash = "8818c39230fd62ddaa6b76734c5d2fd3b6ccda8d406e6861d35246ed616c30fe";
    private const string D12ResponseHash = "709085efb3ac088d0e2991e7e9692284c33bef9ab9b669f6262970b7c0547f2f";
    private const string D12AuthorizationHash = "09d02e4c05bbf6fee5c389eac0418c94abab7650cd35df2f080bf0b8810b68d8";
    private const string D12JournalHash = "96c696c17e12242542575b5335fb402a4b965b12052115542e110e0579b7db74";

    private static string D12FailureDirectory() => D11LiveLedgerPath() + "-host-d12-failure";

    private static string D12OwnerLedgerSnapshot()
    {
        var directory = D11PositiveOwnerDirectory();
        var names = new[] { "owner-session.claim", "prepared-plan.json", "human-consent.json", "execution-result.json", "terminal.json" };
        Assert.Equal(names.Order(StringComparer.Ordinal), Directory.EnumerateFileSystemEntries(directory)
            .Select(file => Path.GetFileName(file)!).Order(StringComparer.Ordinal));
        return CanonicalJson.Hash(names.Order(StringComparer.Ordinal).Select(name => new
        {
            Name = name,
            Sha256 = BoundedHash(Path.Combine(directory, name)),
        }).ToArray()).Value;
    }

    [Fact]
    public void D12_failure_projection_refuses_invalid_cases_and_binds_exact_source()
    {
        var files = new[]
        {
            new EngineeringSourceFile("app.js", "Script", "// inert fixture", Sha256Hex.Of("// inert fixture").Value, HexId.New(), "fixture"),
            new EngineeringSourceFile("index.html", "Entry", "<html></html>", Sha256Hex.Of("<html></html>").Value, HexId.New(), "fixture"),
        };
        var hash = new string('a', 64);
        var identity = new NativeEvaluationIdentity(HexId.New(), HexId.New(), HexId.New(), hash, hash, hash,
            "fixture", SourceFingerprints.Of(files), hash, hash, hash, hash, hash, hash, hash, hash, hash,
            hash, hash, NativeEvaluationIdentity.CurrentProfileSha256(), hash);
        var attempt = HexId.New();
        var observations = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["mouse_2_plus_3_equals_5"] = true,
            ["keyboard_12_5_divided_by_2"] = true,
            ["decimal_0_1_plus_0_2"] = true,
            ["backspace_and_divide_by_zero"] = true,
            ["back_and_history_recall"] = true,
            ["history_survives_page_reload"] = false,
            ["history_survives_browser_restart"] = false,
        };
        RuntimeFailureInvestigation Prepare() => RuntimeFailureInvestigation.Prepare(identity, attempt,
            hash, hash, hash, hash, hash, JsonSerializer.SerializeToElement(observations), files);
        var projected = Prepare();
        Assert.Equal(new[] { "history:2", "history:3" }, projected.FailedCriteria.Select(item => item.CriterionId));
        Assert.Equal(projected.Digest(), Prepare().Digest());
        Assert.Equal(2, projected.MaximumCorrectiveChildren);
        Assert.False(projected.RepairAuthorized || projected.ExecutionEnabled || projected.Verified);
        observations["history_survives_page_reload"] = true;
        observations["history_survives_browser_restart"] = true;
        Assert.Throws<DomainException>(() => Prepare());
        observations.Remove("history_survives_browser_restart");
        Assert.Throws<DomainException>(() => Prepare());
    }

    [Fact]
    public async Task D12_reconcile_failed_runtime_and_prepare_investigation_without_inference()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_D12_FAILURE_READBACK") != "1")
        {
            Assert.Skip("Explicit owner-local failed runtime readback only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var commit = D11Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(Token);
        budget.CancelAfter(TimeSpan.FromHours(2));
        var token = budget.Token;
        var input = await ReadD11NativePreparationAsync(token);
        var retained = input.Retained;
        var positive = Assert.Single(input.Candidates, item => item.Scenario == "positive");
        var negative = Assert.Single(input.Candidates, item => item.Scenario == "negative-history-persistence");
        var package = Assert.Single(retained.Packages, item => item.Scenario == "positive");
        var failurePath = Path.GetFullPath(D11Required("CA_V8_D12_FAILED_VALIDATION"));
        var failureHash = BoundedHash(failurePath);
        var failure = await ReadValidationAsync(failurePath, token);
        Assert.Equal(D12FailedCommit, Field(failure, "commit"));
        Assert.Equal("Live", Field(failure, "phase"));
        Assert.Equal("Failed", Field(failure, "status"));
        Assert.Equal("V8_D11_POSITIVE_RUNTIME_ATTEMPT_FAIL", Field(failure, "marker"));
        Assert.True(failure.GetProperty("generatedSourceExecuted").GetBoolean());
        var stages = failure.GetProperty("stages").EnumerateArray().ToArray();
        Assert.Equal(new[] { "format", "build", "exact-positive-owner-session" }, stages.Select(item => Field(item, "name")));
        Assert.Equal(new[] { 0, 0, 2 }, stages.Select(item => item.GetProperty("exitCode").GetInt32()));
        var failedReportPath = Path.Combine(Path.GetDirectoryName(failurePath)!, "private-review", "d11-positive-owner.json");
        var failedReportHash = BoundedHash(failedReportPath);
        var report = await ReadBoundedJsonAsync(failedReportPath, token);
        var originalLedgerHash = D12OwnerLedgerSnapshot();
        var ledger = D11PositiveOwnerDirectory();
        var terminal = await ReadBoundedJsonAsync(Path.Combine(ledger, "terminal.json"), token);
        Assert.Equal(CanonicalJson.Hash(report), CanonicalJson.Hash(terminal));
        Assert.Equal(D12FailedCommit, Field(report, "commit"));
        Assert.Equal("IndependentCleanupReadback", Field(report, "stage"));
        Assert.Equal(D12FailedBinding, Field(report, "bindingSha256"));
        Assert.Equal(D11ConsumedCommission, Field(report, "commissionSha256"));
        Assert.Equal("positive", Field(report, "scenario"));
        Assert.False(report.GetProperty("passed").GetBoolean());
        foreach (var flag in new[] { "actualConsentSupplied", "generatedSourceExecuted", "executionPlanPrepared", "ownerPipeProbePassed" })
        {
            Assert.True(report.GetProperty(flag).GetBoolean());
        }

        foreach (var flag in new[] { "actualInferenceRequested", "sourceRegenerated", "executionEnabled", "runtimeQualified", "productAccepted" })
        {
            Assert.False(report.GetProperty(flag).GetBoolean());
        }

        var plan = (await ReadBoundedJsonAsync(Path.Combine(ledger, "prepared-plan.json"), token))
            .Deserialize<NativeQualificationExecutionPlan>(CandidatePreparationJson)!;
        var result = (await ReadBoundedJsonAsync(Path.Combine(ledger, "execution-result.json"), token))
            .Deserialize<NativeQualificationExecutionResult>(CandidatePreparationJson)!;
        Assert.Equal(CanonicalJson.Hash(plan), CanonicalJson.Hash(report.GetProperty("executionPlan")));
        Assert.Equal(CanonicalJson.Hash(result), CanonicalJson.Hash(report.GetProperty("executionResult")));
        Assert.Equal(positive.NativeIdentity, plan.Preflight.Identity);
        Assert.Equal(D12FailedPlan, plan.ExecutionPlanSha256);
        Assert.Equal(D12FailedAttempt, plan.Preflight.AttemptId);
        Assert.Equal(NativeQualificationExpectedOutcome.ChecksPassedNotVerified, plan.Preflight.ExpectedOutcome);
        Assert.Equal(D12AuthorizationHash, result.Authorization.ReceiptSha256);
        Assert.Equal(D12CleanupHash, result.CleanupReceiptSha256);
        Assert.Equal(D12ResponseHash, result.Observation.ResponseSha256);
        Assert.Equal(D12JournalHash, result.Observation.JournalSha256);
        Assert.False(result.ExpectedOutcomeObserved);
        var claim = await ReadBoundedJsonAsync(Path.Combine(ledger, "owner-session.claim"), token);
        Assert.Equal(D12FailedBinding, Field(claim, "bindingSha256"));
        Assert.Equal(positive.NativeReviewConfirmation, Field(claim, "positiveReview"));
        var consent = await ReadBoundedJsonAsync(Path.Combine(ledger, "human-consent.json"), token);
        Assert.Equal(plan.ExecutionPlanSha256, Field(consent, "planSha256"));
        Assert.Equal(Sha256Hex.Of(plan.Confirmation).Value, Field(consent, "confirmationSha256"));
        Assert.Equal(result.Authorization.ConfirmationSha256, Field(consent, "confirmationSha256"));

        var priorReadinessPath = D11Required("CA_V8_D11_READINESS_VALIDATION");
        var priorPreparationPath = D11Required("CA_V8_D12_POSITIVE_PREPARED_VALIDATION");
        var priorReadinessHash = BoundedHash(priorReadinessPath);
        var priorPreparationHash = BoundedHash(priorPreparationPath);
        var priorReadiness = await ReadValidationAsync(priorReadinessPath, token);
        var priorPreparation = await ReadValidationAsync(priorPreparationPath, token);
        Assert.Equal(D11AcceptedReadinessCommit, Field(priorReadiness, "commit"));
        Assert.Equal("Passed", Field(priorReadiness, "status"));
        Assert.Equal("V8_D11_NATIVE_READINESS_PASS", Field(priorReadiness, "marker"));
        Assert.Equal(D12FailedCommit, Field(priorPreparation, "commit"));
        Assert.Equal("Passed", Field(priorPreparation, "status"));
        Assert.Equal("V8_D11_POSITIVE_OWNER_PREPARATION_PASS", Field(priorPreparation, "marker"));
        Assert.Equal(D12FailedBinding, Field(priorPreparation, "bindingSha256"));
        var priorReadinessReportPath = Field(priorReadiness, "privateReview");
        var priorPreparationReportPath = Field(priorPreparation, "privateReview");
        var priorReadinessReportHash = BoundedHash(priorReadinessReportPath);
        var priorPreparationReportHash = BoundedHash(priorPreparationReportPath);
        Assert.Equal(Field(priorReadiness, "reportSha256"), priorReadinessReportHash);
        Assert.Equal(Field(priorPreparation, "reportSha256"), priorPreparationReportHash);
        Assert.Equal(Field(report, "readinessValidationSha256"), priorReadinessHash);
        Assert.Equal(Field(report, "readinessReportSha256"), priorReadinessReportHash);
        Assert.Equal(Field(claim, "validationSha256"), priorPreparationHash);
        Assert.Equal(Field(claim, "reportSha256"), priorPreparationReportHash);
        Assert.Equal(Field(priorReadiness, "bindingSha256"), Field(report, "readinessBindingSha256"));
        var observed = NativeQualificationObservation.Validate(plan, result.Authorization, result.Observation.ResponseJson);
        Assert.Equal(result.Observation, observed);
        Assert.Equal("TESTS_FAILED", observed.Status);
        Assert.Equal(0, observed.Passed);
        Assert.Equal(7, observed.Completed);
        Assert.Equal(7, observed.Required);
        using var response = JsonDocument.Parse(observed.ResponseJson);
        var cases = response.RootElement.GetProperty("result").GetProperty("observations").GetProperty("cases");
        var investigation = RuntimeFailureInvestigation.Prepare(positive.NativeIdentity, D12FailedAttempt,
            D12FailedPlan, D12AuthorizationHash, D12ResponseHash, D12CleanupHash, D12JournalHash, cases, package.SourceFiles);
        Assert.Equal(7, investigation.FailedCriteria.Count);
        Assert.Equal(2, investigation.MaximumCorrectiveChildren);
        Assert.False(investigation.RepairAuthorized || investigation.ExecutionEnabled || investigation.Verified);

        // Failure projection controls: no fabricated success, missing case, wrong source
        // or cross-candidate identity may become an investigation package.
        Assert.Throws<DomainException>(() => RuntimeFailureInvestigation.Prepare(negative.NativeIdentity, D12FailedAttempt,
            D12FailedPlan, D12AuthorizationHash, D12ResponseHash, D12CleanupHash, D12JournalHash, cases, package.SourceFiles));
        Assert.Throws<DomainException>(() => RuntimeFailureInvestigation.Prepare(positive.NativeIdentity, D12FailedAttempt,
            D12FailedPlan, D12AuthorizationHash, D12ResponseHash, D12CleanupHash, D12JournalHash,
            JsonSerializer.SerializeToElement(new { }), package.SourceFiles));
        var tampered = package.SourceFiles.Select(file => file with { Content = file.Content + " " }).ToArray();
        Assert.Throws<DomainException>(() => RuntimeFailureInvestigation.Prepare(positive.NativeIdentity, D12FailedAttempt,
            D12FailedPlan, D12AuthorizationHash, D12ResponseHash, D12CleanupHash, D12JournalHash, cases, tampered));

        var output = Path.GetFullPath(D11Required("CA_V8_D12_FAILURE_REPORT"));
        var workspace = Path.GetDirectoryName(output)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        var previous = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
        Assert.Null(previous);
        Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable,
            JsonSerializer.Serialize(retained.Original.BinderPins, CandidatePreparationJson));
        var stage = "IndependentRetainedReadback";
        var passed = false;
        string? databaseHash = null;
        string? observationHash = null;
        var durable = new BoundedCommissionLedger(D12FailureDirectory());
        var envelope = new
        {
            Version = "v8-d12-runtime-failure-evidence-v1",
            CommissionSha256 = D11ConsumedCommission,
            OriginalCommit = D12FailedCommit,
            OriginalBindingSha256 = D12FailedBinding,
            FailedValidationSha256 = failureHash,
            FailedReportSha256 = failedReportHash,
            OwnerLedgerSha256 = originalLedgerHash,
            input.IntegrationBindingSha256,
            input.IntegrationLedgerSha256,
            input.QaLedgerSha256,
            ReadinessValidationSha256 = priorReadinessHash,
            ReadinessReportSha256 = priorReadinessReportHash,
            PreparationValidationSha256 = priorPreparationHash,
            PreparationReportSha256 = priorPreparationReportHash,
            Investigation = investigation,
            InvestigationSha256 = investigation.Digest(),
            NegativeCandidate = negative.NativeIdentity,
            NegativeStrategy = "Retain the original unexecuted negative. After a positive child passes all seven cases, derive a separately bound persistence-only negative from that exact positive source. Require byte-preservation outside the reviewed persistence edit, five passing non-persistence cases, exactly history:2 and history:3 failing, fresh approvals and independent cleanup.",
        };
        var binding = CanonicalJson.Hash(envelope).Value;
        try
        {
            await RequireCommissioningModelsAsync(retained.Binding.Scoped.Preparation.ModelPins, defaults, catalog, token);
            Assert.Equal(retained.Binding.ServerVersion, await catalog.ReadAsync(token));
            var copy = Path.Combine(workspace, "disposable-readback");
            databaseHash = await CopyD11CoverageSnapshotAsync(copy, token);
            using (var snapshot = TestHost.Open(copy, qualificationServices: services =>
            {
                services.AddSingleton(defaults);
                services.AddSingleton<IModelCatalog>(catalog);
                services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
            }))
            {
                var services = snapshot.Services;
                _ = await RequireD11NativeReadinessAsync(services, defaults, input, token, reconciledAttempt: D12FailedAttempt);
                var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                await using var db = await contexts.CreateDbContextAsync(token);
                var review = await db.NativeEvaluationReviews.AsNoTracking().SingleAsync(token);
                Assert.Equal(positive.NativeIdentity, review.Identity);
                Assert.Equal(NativeEvaluationReviewState.Reviewed, review.State);
                Assert.False(review.IsSuccessor());
                var proposal = await db.NativeExecutionProposals.AsNoTracking().SingleAsync(token);
                Assert.Equal(review.Id, proposal.ReviewId);
                Assert.Equal(plan.Preflight.ProposalId, proposal.Id);
                Assert.Equal(plan.Preflight.AuthorizationSha256, proposal.AuthorizationSha256);
                Assert.Equal(NativeEvaluationProposalState.Revoked, proposal.State);
                var admission = await db.NativePilotAdmissions.AsNoTracking().SingleAsync(token);
                Assert.Equal(plan.Preflight.AdmissionId, admission.Id);
                Assert.Equal(proposal.Id, admission.ProposalId);
                Assert.Equal(D12FailedAttempt, admission.AttemptId);
                Assert.Equal(plan.Preflight.ConsentSha256, admission.ConsentSha256);
                Assert.Equal(plan.Preflight.TransportSha256, admission.TransportSha256);
                Assert.Equal(plan.Preflight.DescriptorSha256, admission.DescriptorSha256);
                Assert.Equal(NativePilotAdmissionState.Revoked, admission.State);
                var attempt = await db.NativePilotAttempts.AsNoTracking().SingleAsync(row => !row.Historical, token);
                Assert.Equal(D12FailedAttempt, attempt.AttemptId);
                Assert.False(await db.NativePilotAttempts.AnyAsync(row => row.CleanupPending, token));
                Assert.False(await db.SourceSmokeReceipts.AnyAsync(row => !row.CleanupConfirmed, token));
                var obligation = await db.NativeDispatchObligations.AsNoTracking().SingleAsync(token);
                Assert.Equal(D12FailedAttempt, obligation.AttemptId);
                Assert.Equal(plan.Preflight.RecoveryIdentitySha256, obligation.IdentitySha256);
                Assert.Equal(plan.Preflight.Identity.ArchiveSha256, obligation.ArchiveSha256);
                Assert.Equal(NativeDispatchObligationState.Interrupted, obligation.State);
                obligation.RequireIntact();
                var cleanup = await db.NativeCleanupReceipts.AsNoTracking().SingleAsync(token);
                Assert.Equal(D12CleanupHash, cleanup.ReceiptSha256);
                Assert.Equal(D12JournalHash, cleanup.JournalSha256);
                cleanup.RequireIntact(obligation);
                var authorization = await db.ActivityEvents.AsNoTracking().SingleAsync(row =>
                    row.ReferenceType == "NativeQualificationExecution", token);
                Assert.Equal(D12FailedAttempt, authorization.ReferenceId);
                Assert.Equal("NativeQualificationExecutionAuthorized", authorization.Kind);
                Assert.Equal(ActivityActor.HumanOwner, authorization.Actor);
                Assert.Equal(ActivityOrigin.HostObservation, authorization.Origin);
                Assert.Equal(positive.ProjectId, authorization.ProjectId.Value);
                Assert.Equal(positive.NativeIdentity.SourceFingerprint, authorization.SourceSha256);
                var reconstructed = NativeQualificationExecutionReceipt.Create(plan, authorization.CreatedUtc);
                Assert.Equal(result.Authorization, reconstructed);
                Assert.Equal(reconstructed, JsonSerializer.Deserialize<NativeQualificationExecutionReceipt>(authorization.PayloadJson!, CandidatePreparationJson));
                Assert.False(await db.NativeEvaluationReviews.AnyAsync(row => row.ProjectId == ProjectId.Parse(negative.ProjectId), token));
                foreach (var candidate in retained.Packages)
                {
                    var project = ProjectId.Parse(candidate.ProjectId);
                    var current = await EfEngineeringVerificationReader.ReadAsync(db, project, candidate.FinalRunId, token);
                    Assert.True(current.LatestSource && current.SourceDiagnosticCurrent);
                    Assert.Equal(CanonicalJson.Hash(candidate.SourceFiles),
                        CanonicalJson.Hash(current.State.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray()));
                    Assert.Equal(candidate.Scope.SourceFingerprint, current.State.SourceFingerprint());
                    Assert.Equal(candidate.Scope.LineageSha256, current.LineageSha256);
                }

                stage = "IndependentArchivedCleanupObservation";
                NativeCleanupObservationCoordinator.RequirePrivateJournalRoot();
                var cleanupPins = retained.Original.AdditionalPins.GetProperty("cleanup").Deserialize<Dictionary<string, string>>(CandidatePreparationJson)!;
                var binder = NativeEvaluationBinderRequest.PrepareInspection(retained.Original.BinderPins);
                var pins = binder.PrepareQualificationCleanupPins(cleanupPins).Observer;
                var request = NativeCleanupObservationRequest.Create(obligation);
                pins.VerifyFiles();
                var independent = await NativePreviewJob.ObserveCleanupAsync(request, pins, token);
                NativePreviewJob.RequireDispatchAbsent(request);
                NativePreviewJob.RequireRecoveryAbsent(request);
                Assert.Equal(cleanup.ContainerId, independent.ContainerId);
                Assert.Equal(cleanup.IdentitySha256, independent.IdentitySha256);
                Assert.Equal(cleanup.JournalSha256, independent.JournalSha256);
                Assert.Equal(cleanup.ObservationSha256, independent.ObservationSha256);
                observationHash = independent.ObservationSha256;
            }

            stage = "PreserveHistoricalEvidence";
            Assert.Equal(databaseHash, BoundedHash(new SqliteDatabase(D11LiveLedgerPath() + "-host").FilePath));
            Assert.Equal(originalLedgerHash, D12OwnerLedgerSnapshot());
            Assert.Equal(failureHash, BoundedHash(failurePath));
            Assert.Equal(failedReportHash, BoundedHash(failedReportPath));
            Assert.Equal(priorReadinessHash, BoundedHash(priorReadinessPath));
            Assert.Equal(priorReadinessReportHash, BoundedHash(priorReadinessReportPath));
            Assert.Equal(priorPreparationHash, BoundedHash(priorPreparationPath));
            Assert.Equal(priorPreparationReportHash, BoundedHash(priorPreparationReportPath));
            Assert.Equal(CanonicalJson.Hash(input), CanonicalJson.Hash(await ReadD11NativePreparationAsync(token)));
            stage = "DurableFailureIngestion";
            // Repeat readback may inspect the SAME immutable record, never replace
            // it or open an inference/admission grant. A torn record fails closed.
            var evidencePath = Path.Combine(durable.DirectoryPath, "runtime-failure.json");
            if (!durable.Consumed)
            {
                durable.WriteOnce("runtime-failure.json", envelope);
            }

            Assert.Equal(new[] { "runtime-failure.json" }, Directory.EnumerateFileSystemEntries(durable.DirectoryPath)
                .Select(file => Path.GetFileName(file)!));
            Assert.Equal(binding, CanonicalJson.Hash(await ReadBoundedJsonAsync(evidencePath, token)).Value);
            stage = "AwaitingSeparateActualInvestigationAuthorization";
            passed = true;
        }
        finally
        {
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, previous);
            new BoundedCommissionLedger(workspace).WriteOnce(Path.GetFileName(output), new
            {
                commit,
                stage,
                passed,
                bindingSha256 = binding,
                commissionSha256 = D11ConsumedCommission,
                originalAttemptId = D12FailedAttempt,
                originalExecutionPlanSha256 = D12FailedPlan,
                originalOwnerLedgerSha256 = originalLedgerHash,
                originalOutcome = "TESTS_FAILED",
                originalPassed = 0,
                originalCompleted = 7,
                independentCleanupReadbackPassed = observationHash is not null,
                independentObservationSha256 = observationHash,
                retainedDatabaseSha256 = databaseHash,
                investigation,
                investigationSha256 = investigation.Digest(),
                negativeIdentityAvailable = passed,
                actualInferenceRequested = false,
                sourceRegenerated = false,
                generatedSourceExecuted = false,
                repairAuthorized = false,
                executionEnabled = false,
                runtimeQualified = false,
                productAccepted = false,
                failureEvidencePath = Path.Combine(durable.DirectoryPath, "runtime-failure.json"),
            });
        }
    }
}
