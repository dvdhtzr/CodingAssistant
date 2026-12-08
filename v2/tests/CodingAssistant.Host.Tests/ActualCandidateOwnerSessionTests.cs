using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string AcceptedActualCoverageCommit = "d91fefe09171355edf3527adf61e7d5d410cbc0a";

    private static JsonElement SelectOwnerReadinessCandidate(JsonElement readiness, string candidateScenario) =>
        Assert.Single(readiness.GetProperty("candidates").EnumerateArray(),
            row => row.GetProperty("scenario").GetString() == candidateScenario);

    [Theory]
    [InlineData("positive", "positive")]
    [InlineData("positive-successor", "positive")]
    [InlineData("post-recovery-readiness", "positive")]
    [InlineData("post-recovery-positive", "positive")]
    [InlineData("negative-history-persistence", "negative-history-persistence")]
    public void Owner_session_mode_selects_the_retained_readiness_candidate(string mode, string expected)
    {
        using var readiness = JsonDocument.Parse("""
            {"candidates":[{"scenario":"positive","available":false},{"scenario":"negative-history-persistence","available":true}]}
            """);
        var candidate = SelectOwnerReadinessCandidate(readiness.RootElement, OwnerCandidateScenario(mode));
        Assert.Equal(expected, candidate.GetProperty("scenario").GetString());
    }

    private static string OwnerCandidateScenario(string scenario) =>
        scenario is "recovery-readiness" or "positive-successor" or "post-recovery-readiness" or "post-recovery-positive" ? "positive" : scenario;

    [Fact]
    public async Task Actual_candidate_owner_session_revalidates_and_prepares_exact_plan()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_ACTUAL_CANDIDATE_OWNER_SESSION") != "1")
        {
            Assert.Skip("Explicit owner-local qualification readiness or live owner session.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing qualification input: " + key);
        var original = Path.GetFullPath(Required("CA_V8_PREPARATION_REPORT"));
        var workspace = Path.Combine(Path.GetDirectoryName(original)!, "private-candidates");
        var replacement = IsReplacementCohort;
        var preparationCommit = replacement ? Required("CA_V8_COMMIT") : AcceptedCandidatePreparationCommit;
        var hostDirectory = CohortHostDirectory(workspace, replacement);
        Assert.True(Directory.Exists(workspace) && Directory.Exists(hostDirectory));
        PrivateDataDirectory.Ensure(workspace);
        PrivateDataDirectory.Ensure(hostDirectory);
        var report = Path.GetFullPath(Required("CA_V8_REPORT"));
        Assert.Equal(workspace, Path.GetDirectoryName(report));
        Assert.False(File.Exists(report));
        Assert.False(File.Exists(report + ".tmp"));
        var coverageFile = Path.GetFullPath(Required("CA_V8_COVERAGE_REPORT"));
        Assert.Equal(workspace, Path.GetDirectoryName(coverageFile));
        PrivateDataDirectory.ValidateFile(coverageFile);
        var scenario = Required("CA_V8_OWNER_SCENARIO");
        Assert.Contains(scenario, new[] { "readiness", "recovery-readiness", "positive", "positive-successor",
            "negative-history-persistence", "post-recovery-readiness", "post-recovery-positive" });
        var recovery = scenario is "recovery-readiness" or "positive-successor";
        var postRecovery = scenario is "post-recovery-readiness" or "post-recovery-positive";
        var live = scenario is not ("readiness" or "recovery-readiness" or "post-recovery-readiness");
        var candidateScenario = OwnerCandidateScenario(scenario);
        Assert.False(replacement && (recovery || postRecovery));
        var coverageCommit = replacement ? preparationCommit : AcceptedActualCoverageCommit;
        var successorConfirmation = Environment.GetEnvironmentVariable("CA_V8_SUCCESSOR_CONFIRMATION");
        var reviewConfirmation = Environment.GetEnvironmentVariable("CA_V8_NATIVE_REVIEW_CONFIRMATION");
        var consentFile = report + ".owner-consent";
        Assert.False(File.Exists(consentFile));
        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        var previous = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(90));
        var token = deadline.Token;
        var timer = Stopwatch.StartNew();
        var results = new List<object>();
        var facts = new Dictionary<string, object?>
        {
            ["passed"] = false,
            ["classification"] = "OWNER_LOCAL_ACTUAL_CANDIDATE_QUALIFICATION_SESSION",
            ["commit"] = Required("CA_V8_COMMIT"),
            ["preparationCommit"] = preparationCommit,
            ["coverageCommit"] = coverageCommit,
            ["scenario"] = scenario,
            ["readinessOnly"] = !live,
            ["stage"] = "Readback",
            ["candidates"] = results,
            ["generatedSourceExecuted"] = false,
            ["sourceRegenerated"] = false,
            ["executionPlanPrepared"] = false,
            ["actualConsentSupplied"] = false,
            ["executionEnabled"] = false,
            ["runtimeQualified"] = false,
            ["productAccepted"] = false,
        };
        async Task SaveAsync()
        {
            facts["elapsedMs"] = timer.ElapsedMilliseconds;
            await File.WriteAllTextAsync(report + ".tmp", JsonSerializer.Serialize(facts, CandidatePreparationJson), CancellationToken.None);
            File.Move(report + ".tmp", report, overwrite: true);
            PrivateDataDirectory.ValidateFile(report);
        }

        try
        {
            await SaveAsync();
            using var originalDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(original, token));
            var header = originalDocument.RootElement;
            Assert.Equal(preparationCommit, header.GetProperty("commit").GetString());
            Assert.Equal("OWNER_LOCAL_ACTUAL_SOURCE_PREPARATION_NO_EXECUTION", header.GetProperty("classification").GetString());
            Assert.Equal(CandidatePreparationVersion, header.GetProperty("version").GetString());
            if (replacement)
            {
                Assert.Equal(ReplacementCohort, header.GetProperty("cohort").GetString());
                Assert.True(header.GetProperty("sourceBuildPreflightPassed").GetBoolean());
                Assert.True(header.GetProperty("originalEvidenceReadbackPassed").GetBoolean());
            }
            Assert.True(header.GetProperty("passed").GetBoolean());
            Assert.Equal("Complete", header.GetProperty("stage").GetString());
            Assert.True(header.GetProperty("restartReadbackPassed").GetBoolean());
            Assert.False(header.GetProperty("generatedSourceExecuted").GetBoolean());
            Assert.False(header.GetProperty("actualConsentSupplied").GetBoolean());
            Assert.False(header.GetProperty("coverageApproved").GetBoolean());
            Assert.Equal(workspace, header.GetProperty("workspace").GetString());
            var summaries = header.GetProperty("candidates").Deserialize<ActualCandidateSummary[]>(CandidatePreparationJson)!;
            Assert.Equal(2, summaries.Length);
            Assert.Equal(new[] { "negative-history-persistence", "positive" },
                summaries.Select(s => s.Scenario).Order(StringComparer.Ordinal));
            Assert.Equal(2, summaries.Select(s => s.ProjectId).Distinct().Count());
            Assert.Equal(2, summaries.Select(s => s.RunId).Distinct().Count());
            Assert.Equal(2, summaries.Select(s => s.SourceSha256).Distinct().Count());
            var packages = new List<ActualCandidateReviewPackage>();
            foreach (var summary in summaries)
            {
                Assert.Equal(summary.Scenario + ".review.json", summary.ReviewFile);
                var file = Path.Combine(workspace, summary.ReviewFile);
                Assert.True(File.Exists(file));
                PrivateDataDirectory.ValidateFile(file);
                var bytes = await File.ReadAllBytesAsync(file, token);
                Assert.InRange(bytes.Length, 1, 2 * 1024 * 1024);
                Assert.Equal(summary.ReviewFileSha256, Sha256Hex.Of(bytes).Value);
                var package = JsonSerializer.Deserialize<ActualCandidateReviewPackage>(bytes, CandidatePreparationJson)!;
                Assert.Equal(summary.PackageSha256, package.PackageSha256);
                Assert.Equal(preparationCommit, package.Commit);
                Assert.Equal(CandidatePreparationVersion, package.Version);
                Assert.Equal(summary.Scenario, package.Scenario);
                Assert.Equal(summary.ProjectId, package.ProjectId);
                Assert.Equal(summary.RunId, package.RunId);
                Assert.Equal(summary.ExpectedOutcome, package.ExpectedOutcome);
                Assert.Equal(summary.SourceSha256, package.Scope.SourceFingerprint);
                Assert.Equal(summary.LineageSha256, package.Scope.LineageSha256);
                Assert.Equal(summary.ArchiveSha256, package.ArchiveSha256);
                Assert.Equal(summary.MappingApprovalSha256, package.Mapping.ApprovalSha256);
                Assert.Equal(defaults.Coder, package.Model);
                Assert.Equal(defaults.Qa, package.QaModel);
                Assert.Equal(Path.GetFullPath(Required("CA_V8_REPO")), package.BinderPins.RepositoryRoot);
                if (replacement)
                {
                    await RequireSourcePreflightAsync(package, file, token);
                }

                packages.Add(package);
            }

            Assert.Equal(2, packages.Select(p => p.Mapping.Confirmation).Distinct().Count());
            var first = packages[0];
            Assert.Equal(first.ModelDigest, packages[1].ModelDigest);
            Assert.Equal(first.QaModelDigest, packages[1].QaModelDigest);
            Assert.Equal(first.ServerVersion, packages[1].ServerVersion);
            Assert.Equal(CanonicalJson.Hash(first.BinderPins), CanonicalJson.Hash(packages[1].BinderPins));
            Assert.Equal(first.HistoricalReceiptNames, packages[1].HistoricalReceiptNames);
            Assert.Equal(first.ModelDigest, await catalog.DigestAsync(defaults.Coder, token));
            Assert.Equal(first.QaModelDigest, await catalog.DigestAsync(defaults.Qa, token));
            Assert.Equal(first.ServerVersion, await catalog.ReadAsync(token));
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable,
                JsonSerializer.Serialize(first.BinderPins, CandidatePreparationJson));
            void Register(IServiceCollection services)
            {
                services.AddSingleton(defaults);
                services.AddSingleton<IModelCatalog>(catalog);
                // No inference of any kind is admitted in the owner session.
                services.AddSingleton<IChatClientFactory>(provider =>
                    new QualificationNoInferenceFactory());
            }

            if (replacement)
            {
                await RequireReplacementHistoryAsync(workspace, preparationCommit, scenario == "negative-history-persistence", token);
                facts["cohort"] = ReplacementCohort;
                facts["originalEvidenceReadbackPassed"] = true;
            }

            using var local = TestHost.Open(hostDirectory, retainDataDirectory: true, qualificationServices: Register);
            var services = local.Services;
            var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            async Task RequireNoPendingDispatchAsync()
            {
                await using var db = await contexts.CreateDbContextAsync(token);
                Assert.False(await db.NativePilotAdmissions.AnyAsync(a => a.State == NativePilotAdmissionState.Prepared, token));
                Assert.False(await db.NativeExecutionProposals.AnyAsync(p => p.State == NativeEvaluationProposalState.Proposed, token));
                if (postRecovery)
                {
                    var pending = Assert.Single(await db.NativePilotAttempts.AsNoTracking().Where(a => a.CleanupPending).ToListAsync(token));
                    Assert.Equal("fc81eb7c429586f9663fd0e8f63a5f94", pending.AttemptId);
                }
                else
                {
                    Assert.False(await db.NativePilotAttempts.AnyAsync(a => a.CleanupPending, token));
                }
                Assert.False(await db.SourceSmokeReceipts.AnyAsync(r => !r.CleanupConfirmed, token));
            }

            await RequireNoPendingDispatchAsync();
            // Validate both original packages against the authoritative retained DB
            // before any native review or attempt reservation.
            foreach (var package in packages)
            {
                var current = await CaptureActualCandidateAsync(services, package.Scenario, ProjectId.Parse(package.ProjectId),
                    package.RunId, package.Commit, package.Model, package.ModelDigest, package.QaModel, package.QaModelDigest,
                    package.ServerVersion, package.BinderPins, package.HistoricalReceiptNames.ToArray(), token);
                // Original package remains immutable. Requalify only the separately
                // versioned launch bridge, never the historical or source evidence.
                Assert.Equal(package.AdditionalPins.GetProperty("inspector").GetString(), current.AdditionalPins.GetProperty("inspector").GetString());
                Assert.Equal(package.AdditionalPins.GetProperty("transportBridge").GetString(), current.AdditionalPins.GetProperty("transportBridge").GetString());
                Assert.Equal(CanonicalJson.Hash(package.AdditionalPins.GetProperty("cleanup")), CanonicalJson.Hash(current.AdditionalPins.GetProperty("cleanup")));
                Assert.True(Sha256Hex.IsValid(package.AdditionalPins.GetProperty("launchBridge").GetString()));
                Assert.Equal(package.PackageSha256, (current with { AdditionalPins = package.AdditionalPins }).PackageSha256);
            }

            using var coverageDoc = JsonDocument.Parse(await File.ReadAllBytesAsync(coverageFile, token));
            var coverage = coverageDoc.RootElement;
            Assert.Equal(coverageCommit, coverage.GetProperty("commit").GetString());
            if (replacement)
            {
                Assert.Equal(ReplacementCohort, coverage.GetProperty("cohort").GetString());
                Assert.True(coverage.GetProperty("originalEvidenceReadbackPassed").GetBoolean());
            }
            Assert.Equal(preparationCommit, coverage.GetProperty("preparationCommit").GetString());
            Assert.Equal("OWNER_LOCAL_ACTUAL_CANDIDATE_COVERAGE_NO_EXECUTION", coverage.GetProperty("classification").GetString());
            Assert.Equal("Complete", coverage.GetProperty("stage").GetString());
            Assert.True(coverage.GetProperty("passed").GetBoolean());
            Assert.Equal(0, coverage.GetProperty("pendingDiscrepancies").GetInt32());
            Assert.Equal(2, coverage.GetProperty("nativePreviewCount").GetInt32());
            Assert.False(coverage.GetProperty("generatedSourceExecuted").GetBoolean());
            Assert.False(coverage.GetProperty("actualConsentSupplied").GetBoolean());
            var coverageRows = coverage.GetProperty("candidates").EnumerateArray().ToArray();
            Assert.Equal(2, coverageRows.Length);

            var advisory = services.GetRequiredService<BehavioralAdvisoryService>();
            async Task<NativeEvaluationPlanningSession> OpenAsync(ActualCandidateReviewPackage package, string reviewId) =>
                await NativeEvaluationPlanningSession.OpenAsync(contexts,
                    services.GetRequiredService<IBehavioralContractInspector>(), defaults,
                    services.GetRequiredService<INativeEvaluationPlanning>(), services.GetRequiredService<INativeEvaluationInspector>(),
                    TimeProvider.System, ProjectId.Parse(package.ProjectId), package.RunId, reviewId, package.BinderPins,
                    services.GetRequiredService<IBehavioralAssertionProjector>(), token);

            // Read back both sealed authorities and native identities. The local report is
            // only a comparison target, never authority. Do not call SealAsync or start QA.
            var verified = new List<(ActualCandidateReviewPackage Package, string AdvisoryId, NativeEvaluationIdentity Identity, bool Available)>();
            foreach (var package in packages)
            {
                facts["stage"] = package.Scenario + ":CurrentNativeIdentity";
                await SaveAsync();
                var row = Assert.Single(coverageRows, c => c.GetProperty("scenario").GetString() == package.Scenario);
                Assert.Equal(package.ProjectId, row.GetProperty("projectId").GetString());
                Assert.Equal(package.RunId, row.GetProperty("runId").GetString());
                Assert.Equal(package.PackageSha256, row.GetProperty("packageSha256").GetString());
                Assert.Equal(0, row.GetProperty("pending").GetInt32());
                var savedReview = row.GetProperty("review").Deserialize<BehavioralAdvisoryView>(CandidatePreparationJson)!;
                var savedAuthority = row.GetProperty("authority").Deserialize<BehavioralCoverageAuthority>(CandidatePreparationJson)!;
                var savedIdentity = row.GetProperty("nativeIdentity").Deserialize<NativeEvaluationIdentity>(CandidatePreparationJson)!;
                var project = ProjectId.Parse(package.ProjectId);
                var currentReview = await advisory.GetAsync(project, savedReview.Id, token);
                Assert.True(currentReview.ReadyForCoverageIntegration);
                Assert.Equal(CanonicalJson.Hash(savedReview), CanonicalJson.Hash(currentReview));
                Assert.Equal(package.Mapping.ApprovalSha256, currentReview.MappingApprovalId);
                Assert.Equal(package.QaModelDigest, currentReview.ModelDigest);
                using var session = await OpenAsync(package, currentReview.Id);
                Assert.Equal(savedIdentity, session.Identity);
                Assert.Equal(savedAuthority.AuthoritySha256, session.Identity.CoverageAuthoritySha256);
                Assert.Equal(package.ArchiveSha256, session.Identity.ArchiveSha256);
                Assert.Equal(package.ArchiveBindingSha256, session.Identity.ArchiveBindingSha256);
                var identityHash = CanonicalJson.Hash(session.Identity).Value;
                await using var db = await contexts.CreateDbContextAsync(token);
                var available = !await db.NativeEvaluationReviews.AnyAsync(r => r.IdentitySha256 == identityHash, token);
                verified.Add((package, currentReview.Id, session.Identity, available));
                results.Add(new
                {
                    package.Scenario,
                    package.PackageSha256,
                    NativeIdentity = session.Identity,
                    Available = available,
                    NativeReviewConfirmation = "REVIEW EVALUATION " + session.Identity.ReviewSha256,
                });
            }

            var target = live || recovery || postRecovery ? Assert.Single(verified, v => v.Package.Scenario == candidateScenario) : verified[0];
            var selected = target.Package;
            var inspectorHash = selected.AdditionalPins.GetProperty("inspector").GetString()!;
            var bridgeHash = selected.AdditionalPins.GetProperty("transportBridge").GetString()!;
            var launchHash = Sha256Hex.Of(File.ReadAllBytes(Path.Combine(selected.BinderPins.RepositoryRoot, NativeQualificationLaunchPins.ScriptPath))).Value;
            var missingObserverHash = Sha256Hex.Of(File.ReadAllBytes(Path.Combine(selected.BinderPins.RepositoryRoot, NativeMissingJournalPins.ScriptPath))).Value;
            facts["currentLaunchBridgeSha256"] = launchHash;
            facts["originalLaunchBridgeSha256"] = selected.AdditionalPins.GetProperty("launchBridge").GetString();
            facts["missingJournalObserverSha256"] = missingObserverHash;
            var cleanupPins = selected.AdditionalPins.GetProperty("cleanup").Deserialize<Dictionary<string, string>>(CandidatePreparationJson)!;
            var receipts = selected.HistoricalReceiptNames;
            NativeCleanupObservationCoordinator.RequirePrivateJournalRoot();
            using var ownerSession = await OpenAsync(selected, target.AdvisoryId);
            Assert.Equal(target.Identity, ownerSession.Identity);
            facts["stage"] = "OwnerPipeReadiness";
            await SaveAsync();
            // Fixed owner pipe probe, no source handoff, no proposal/attempt.
            await ownerSession.ProbeQualificationOwnerAsync(inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token);
            facts["ownerPipeProbePassed"] = true;
            NativeQualificationSuccessorPlan? successor = null;
            NativeMissingJournalPlan? missingPlan = null;
            NativeQualificationExecutionPlan? failedPlan = null;
            if (postRecovery)
            {
                Assert.False(target.Available);
                Assert.True(Assert.Single(verified, v => v.Package.Scenario == "negative-history-persistence").Available);
                var failedFile = Path.GetFullPath(Required("CA_V8_FAILED_OWNER_REPORT"));
                Assert.Equal(workspace, Path.GetDirectoryName(failedFile));
                PrivateDataDirectory.ValidateFile(failedFile);
                using var failure = JsonDocument.Parse(await File.ReadAllBytesAsync(failedFile, token));
                var failed = failure.RootElement;
                Assert.Equal("03916a05bae91b8486f02b3c4fa121abb730f298", failed.GetProperty("commit").GetString());
                Assert.Equal("positive-successor", failed.GetProperty("scenario").GetString());
                Assert.Equal("AuthorizedQualificationAttempt", failed.GetProperty("stage").GetString());
                Assert.Equal("PILOT_TRANSPORT_RESPONSE_INVALID", failed.GetProperty("failureCode").GetString());
                Assert.True(failed.GetProperty("actualConsentSupplied").GetBoolean());
                Assert.False(failed.GetProperty("passed").GetBoolean());
                Assert.Equal(JsonValueKind.Null, failed.GetProperty("generatedSourceExecuted").ValueKind);
                failedPlan = failed.GetProperty("executionPlan").Deserialize<NativeQualificationExecutionPlan>(CandidatePreparationJson)!;
                Assert.Equal("fc81eb7c429586f9663fd0e8f63a5f94", failedPlan.Preflight.AttemptId);
                Assert.Equal(failed.GetProperty("executionPlan").GetProperty("executionPlanSha256").GetString(), failedPlan.ExecutionPlanSha256);
                Assert.Equal(target.Identity, failedPlan.Preflight.Identity);
                facts["stage"] = "MissingJournalRecoveryPreview";
                await SaveAsync();
                missingPlan = await ownerSession.PreviewMissingJournalAsync(failedPlan, inspectorHash, bridgeHash,
                    receipts, cleanupPins, missingObserverHash, token);
                facts["missingJournalPlan"] = missingPlan;
                facts["retiredExecutionPlanSha256"] = failedPlan.ExecutionPlanSha256;
                await SaveAsync();
                if (!live)
                {
                    facts["stage"] = "DisposableMissingJournalRecovery";
                    await SaveAsync();
                    await ValidateDisposableMissingJournalRecoveryAsync(selected.BinderPins, inspectorHash, bridgeHash,
                        receipts, cleanupPins, launchHash, missingObserverHash, async checkpoint =>
                        {
                            facts["disposableRecoveryCheckpoint"] = checkpoint;
                            await SaveAsync();
                        }, token);
                    facts["disposableMissingJournalRecoveryPassed"] = true;
                    await using var db = await contexts.CreateDbContextAsync(token);
                    Assert.Equal(2, await db.NativeEvaluationReviews.CountAsync(token));
                    Assert.Equal(2, await db.NativeExecutionProposals.CountAsync(token));
                    Assert.Equal(2, await db.NativePilotAdmissions.CountAsync(token));
                    Assert.Single(await db.NativeDispatchObligations.ToListAsync(token));
                    Assert.Single(await db.NativePilotAttempts.Where(a => a.CleanupPending).ToListAsync(token));
                    Assert.Empty(await db.NativeMissingJournalDispositions.ToListAsync(token));
                    Assert.Empty(await db.NativeCleanupReceipts.ToListAsync(token));
                    facts["stage"] = "Complete";
                    facts["passed"] = true;
                    return;
                }
            }

            if (recovery)
            {
                Assert.False(target.Available);
                var cancelledFile = Path.GetFullPath(Required("CA_V8_CANCELLED_OWNER_REPORT"));
                Assert.Equal(workspace, Path.GetDirectoryName(cancelledFile));
                PrivateDataDirectory.ValidateFile(cancelledFile);
                using var cancelledDoc = JsonDocument.Parse(await File.ReadAllBytesAsync(cancelledFile, token));
                var cancelled = cancelledDoc.RootElement;
                Assert.Equal("8836ef4807e0f933a17f1b1316ae064eaab9d148", cancelled.GetProperty("commit").GetString());
                Assert.Equal("OWNER_LOCAL_ACTUAL_CANDIDATE_QUALIFICATION_SESSION", cancelled.GetProperty("classification").GetString());
                Assert.Equal("positive", cancelled.GetProperty("scenario").GetString());
                Assert.Equal("OwnerCancelled", cancelled.GetProperty("stage").GetString());
                Assert.True(cancelled.GetProperty("executionPlanPrepared").GetBoolean());
                Assert.False(cancelled.GetProperty("generatedSourceExecuted").GetBoolean());
                Assert.False(cancelled.GetProperty("actualConsentSupplied").GetBoolean());
                var retired = cancelled.GetProperty("executionPlan").Deserialize<NativeQualificationExecutionPlan>(CandidatePreparationJson)!;
                Assert.Equal(target.Identity, retired.Preflight.Identity);
                facts["stage"] = "ReadOnlySuccessorEligibility";
                await SaveAsync();
                successor = await ownerSession.PreviewSuccessorAsync(inspectorHash, bridgeHash, receipts, token);
                Assert.Equal(successor, await ownerSession.PreviewSuccessorAsync(inspectorHash, bridgeHash, receipts, token));
                Assert.Equal(retired.Preflight.ProposalId, successor.Binding.PredecessorProposalId);
                Assert.Equal(retired.Preflight.AdmissionId, successor.Binding.PredecessorAdmissionId);
                Assert.Equal(retired.Preflight.AttemptId, successor.Binding.PredecessorAttemptId);
                Assert.Equal(retired.Preflight.AuthorizationSha256, successor.Binding.PredecessorAuthorizationSha256);
                Assert.Equal(retired.Preflight.ConsentSha256, successor.Binding.PredecessorConsentSha256);
                Assert.Equal(retired.Preflight.DescriptorSha256, successor.Binding.PredecessorDescriptorSha256);
                Assert.Equal(retired.Preflight.TransportSha256, successor.Binding.PredecessorTransportSha256);
                // Wrong or stale approval cannot stage any successor. The valid phrase
                // is deliberately never passed in recovery-readiness.
                var denied = await Assert.ThrowsAsync<DomainException>(() => ownerSession.StageSuccessorAsync(successor,
                    retired.Confirmation, inspectorHash, bridgeHash, receipts, token));
                Assert.Equal(ErrorCode.ApprovalMismatch, denied.Error);
                facts["successorPlan"] = successor;
                facts["successorReviewConfirmation"] = successor.ReviewConfirmation(target.Identity);
                facts["retiredExecutionPlanSha256"] = retired.ExecutionPlanSha256;
                facts["wrongSuccessorConfirmationRefused"] = true;
                await SaveAsync();
            }

            if (!live)
            {
                await using (var db = await contexts.CreateDbContextAsync(token))
                {
                    if (recovery)
                    {
                        Assert.NotNull(successor);
                        Assert.True(Assert.Single(verified, v => v.Package.Scenario == "negative-history-persistence").Available);
                        var binding = successor.Binding;
                        var originalReview = Assert.Single(await db.NativeEvaluationReviews.ToListAsync(token));
                        Assert.Equal(binding.PredecessorReviewId, originalReview.Id);
                        var originalProposal = Assert.Single(await db.NativeExecutionProposals.ToListAsync(token));
                        Assert.Equal(binding.PredecessorProposalId, originalProposal.Id);
                        Assert.Equal(NativeEvaluationProposalState.Revoked, originalProposal.State);
                        var originalAdmission = Assert.Single(await db.NativePilotAdmissions.ToListAsync(token));
                        Assert.Equal(binding.PredecessorAdmissionId, originalAdmission.Id);
                        Assert.Equal(NativePilotAdmissionState.Revoked, originalAdmission.State);
                        var permanent = await db.NativePilotAttempts.SingleAsync(a => a.AttemptId == binding.PredecessorAttemptId, token);
                        Assert.False(permanent.Historical);
                        Assert.False(permanent.CleanupPending);
                        Assert.False(await db.ActivityEvents.AnyAsync(e => e.ReferenceType == "NativeQualificationSuccessor", token));
                    }
                    else
                    {
                        Assert.All(verified, v => Assert.True(v.Available, "An exact candidate identity has already been used."));
                        Assert.Equal(replacement ? 3 : 0, await db.NativeEvaluationReviews.CountAsync(token));
                        Assert.Equal(replacement ? 3 : 0, await db.NativeExecutionProposals.CountAsync(token));
                        Assert.Equal(replacement ? 3 : 0, await db.NativePilotAdmissions.CountAsync(token));
                    }

                    Assert.Equal(replacement ? 2 : 0, await db.NativeDispatchObligations.CountAsync(token));
                    Assert.Equal(replacement ? 1 : 0, await db.NativeCleanupReceipts.CountAsync(token));
                    Assert.Equal(replacement ? 2 : 0, await db.ActivityEvents.CountAsync(e => e.ReferenceType == "NativeQualificationExecution", token));
                }

                if (recovery)
                {
                    facts["stage"] = "DisposableSuccessorLifecycle";
                    await SaveAsync();
                    await ValidateDisposableSuccessorLifecycleAsync(selected.BinderPins, inspectorHash, bridgeHash,
                        receipts, cleanupPins, launchHash, token);
                    facts["disposableSuccessorLifecyclePassed"] = true;
                }

                facts["stage"] = "Complete";
                facts["passed"] = true;
                return;
            }

            // Local readiness is a prerequisite, not authority: require the same
            // implementation commit and exact candidate identity, then recapture the
            // complete durable evidence again in this live session.
            var readinessFile = Path.GetFullPath(Required("CA_V8_OWNER_READINESS_REPORT"));
            Assert.Equal(workspace, Path.GetDirectoryName(readinessFile));
            PrivateDataDirectory.ValidateFile(readinessFile);
            using var readinessDoc = JsonDocument.Parse(await File.ReadAllBytesAsync(readinessFile, token));
            var ready = readinessDoc.RootElement;
            Assert.Equal(Required("CA_V8_COMMIT"), ready.GetProperty("commit").GetString());
            Assert.Equal("OWNER_LOCAL_ACTUAL_CANDIDATE_QUALIFICATION_SESSION", ready.GetProperty("classification").GetString());
            Assert.Equal("Complete", ready.GetProperty("stage").GetString());
            Assert.True(ready.GetProperty("passed").GetBoolean());
            Assert.True(ready.GetProperty("readinessOnly").GetBoolean());
            if (replacement)
            {
                Assert.Equal(ReplacementCohort, ready.GetProperty("cohort").GetString());
                Assert.True(ready.GetProperty("originalEvidenceReadbackPassed").GetBoolean());
            }
            Assert.True(ready.GetProperty("ownerPipeProbePassed").GetBoolean());
            Assert.False(ready.GetProperty("executionPlanPrepared").GetBoolean());
            Assert.False(ready.GetProperty("actualConsentSupplied").GetBoolean());
            Assert.False(ready.GetProperty("generatedSourceExecuted").GetBoolean());
            facts["stage"] = "SameCommitReadinessReadback";
            await SaveAsync();
            var readyCandidate = SelectOwnerReadinessCandidate(ready, candidateScenario);
            Assert.Equal(selected.PackageSha256, readyCandidate.GetProperty("packageSha256").GetString());
            Assert.Equal(target.Identity, readyCandidate.GetProperty("nativeIdentity").Deserialize<NativeEvaluationIdentity>(CandidatePreparationJson));
            facts["stage"] = "ExactNativeReview";
            await SaveAsync();
            NativeEvaluationReview staged;
            if (postRecovery)
            {
                Assert.NotNull(missingPlan);
                Assert.NotNull(failedPlan);
                Assert.Equal("post-recovery-readiness", ready.GetProperty("scenario").GetString());
                Assert.True(ready.GetProperty("disposableMissingJournalRecoveryPassed").GetBoolean());
                Assert.Equal(launchHash, ready.GetProperty("currentLaunchBridgeSha256").GetString());
                Assert.Equal(missingObserverHash, ready.GetProperty("missingJournalObserverSha256").GetString());
                Assert.Equal(missingPlan, ready.GetProperty("missingJournalPlan").Deserialize<NativeMissingJournalPlan>(CandidatePreparationJson));
                var recoveryConfirmation = Required("CA_V8_POST_RECOVERY_CONFIRMATION");
                Assert.Equal(missingPlan.Confirmation, recoveryConfirmation);
                staged = await ownerSession.CommitMissingJournalAndReviewAsync(failedPlan, missingPlan, recoveryConfirmation,
                    inspectorHash, bridgeHash, receipts, cleanupPins, missingObserverHash, token);
                Assert.True(staged.IsSuccessor());
                Assert.Equal(NativeEvaluationReviewState.Reviewed, staged.State);
                facts["postRecoveryReviewId"] = staged.Id;
                await using var db = await contexts.CreateDbContextAsync(token);
                var disposition = await db.NativeMissingJournalDispositions.AsNoTracking().SingleAsync(token);
                Assert.Equal(missingPlan.PlanSha256, disposition.PlanSha256);
                Assert.False((await db.NativePilotAttempts.SingleAsync(a => a.AttemptId == failedPlan.Preflight.AttemptId, token)).CleanupPending);
                Assert.Empty(await db.NativeCleanupReceipts.ToListAsync(token));
                facts["missingJournalDispositionSha256"] = disposition.ReceiptSha256;
                facts["stage"] = "MissingJournalDispositionCommitted";
                await SaveAsync();
            }
            else if (recovery)
            {
                Assert.NotNull(successor);
                Assert.Equal("recovery-readiness", ready.GetProperty("scenario").GetString());
                Assert.False(readyCandidate.GetProperty("available").GetBoolean());
                Assert.Equal(successor, ready.GetProperty("successorPlan").Deserialize<NativeQualificationSuccessorPlan>(CandidatePreparationJson));
                Assert.Equal(successor.Confirmation, successorConfirmation);
                Assert.Equal(successor.ReviewConfirmation(target.Identity), reviewConfirmation);
                staged = await ownerSession.StageSuccessorAsync(successor, successorConfirmation, inspectorHash, bridgeHash, receipts, token);
                Assert.True(staged.IsSuccessor());
                Assert.NotEqual(successor.Binding.PredecessorReviewId, staged.Id);
                Assert.Equal(reviewConfirmation, staged.ReviewConfirmation());
            }
            else
            {
                Assert.True(readyCandidate.GetProperty("available").GetBoolean());
                Assert.True(target.Available, "This exact candidate identity already has a native review; never replace or replay it.");
                Assert.Equal("REVIEW EVALUATION " + ownerSession.Identity.ReviewSha256, reviewConfirmation);
                staged = await ownerSession.StageAsync(target.Identity.ReviewSha256, HexId.New(), token);
            }
            if (!postRecovery)
            {
                await ownerSession.AcknowledgeAsync(staged.Id, reviewConfirmation!, token);
            }
            var proposal = await ownerSession.ProposeAsync(staged.Id, HexId.New(), token);
            try
            {
                facts["stage"] = "ExactAttemptPreparation";
                facts["proposalId"] = proposal.Id;
                await SaveAsync();
                var attempt = HexId.New();
                var admission = await ownerSession.PrepareAdmissionAsync(proposal.Id, HexId.New(), attempt,
                    inspectorHash, bridgeHash, receipts, token);
                if (successor is not null)
                {
                    Assert.NotEqual(successor.Binding.PredecessorProposalId, proposal.Id);
                    Assert.NotEqual(successor.Binding.PredecessorAdmissionId, admission.Id);
                    Assert.NotEqual(successor.Binding.PredecessorAttemptId, attempt);
                }

                if (postRecovery)
                {
                    Assert.NotNull(failedPlan);
                    Assert.NotEqual(failedPlan.Preflight.ProposalId, proposal.Id);
                    Assert.NotEqual(failedPlan.Preflight.AdmissionId, admission.Id);
                    Assert.NotEqual(failedPlan.Preflight.AttemptId, attempt);
                    Assert.NotEqual(missingPlan!.Binding.Original.PredecessorAttemptId, attempt);
                }

                var expected = candidateScenario == "positive" ? NativeQualificationExpectedOutcome.ChecksPassedNotVerified :
                    NativeQualificationExpectedOutcome.TestsFailed;
                Assert.Equal(expected.ToString(), selected.ExpectedOutcome);
                var plan = await ownerSession.PrepareExecutionQualificationPlanAsync(proposal.Id, admission.Id, attempt,
                    expected, inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token);
                Assert.Equal(target.Identity, plan.Preflight.Identity);
                Assert.Equal(selected.ArchiveSha256, plan.Preflight.Identity.ArchiveSha256);
                Assert.Equal(expected, plan.Preflight.ExpectedOutcome);
                if (successor is not null)
                {
                    Assert.NotEqual((string)facts["retiredExecutionPlanSha256"]!, plan.ExecutionPlanSha256);
                    facts["successorReviewId"] = staged.Id;
                }
                Assert.False(plan.ProductionExecutionEnabled);
                Assert.True(Sha256Hex.IsValid(plan.ExecutionPlanSha256));
                var recaptured = await ownerSession.PrepareExecutionQualificationPlanAsync(proposal.Id, admission.Id, attempt,
                    expected, inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token);
                Assert.Equal(plan, recaptured);
                await using (var db = await contexts.CreateDbContextAsync(token))
                {
                    Assert.False(await db.NativeDispatchObligations.AnyAsync(o => o.AttemptId == attempt, token));
                    Assert.False((await db.NativePilotAttempts.SingleAsync(a => a.AttemptId == attempt, token)).CleanupPending);
                }

                // The local owner reviews the plan while this very session owns the
                // lease. Never read executable confirmation from env or from the plan.
                // A bounded, private, one-shot file transports the human's separate
                // exact confirmation; cancellation/timeout retires this attempt.
                facts["stage"] = "AwaitingExactOwnerAuthorization";
                facts["executionPlanPrepared"] = true;
                facts["executionPlan"] = plan;
                facts["candidateExpectedOutcome"] = selected.ExpectedOutcome;
                using var approvalDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                approvalDeadline.CancelAfter(TimeSpan.FromMinutes(20));
                facts["authorizationDeadlineUtc"] = DateTimeOffset.UtcNow.AddMinutes(20);
                await SaveAsync();
                string? confirmation = null;
                {
                    try
                    {
                        while (!File.Exists(consentFile))
                        {
                            await Task.Delay(500, approvalDeadline.Token);
                        }

                        PrivateDataDirectory.ValidateFile(consentFile);
                        Assert.InRange(new FileInfo(consentFile).Length, 1L, 512L);
                        confirmation = await File.ReadAllTextAsync(consentFile, approvalDeadline.Token);
                        approvalDeadline.Token.ThrowIfCancellationRequested();
                        File.Delete(consentFile);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        facts["stage"] = "AuthorizationTimedOut";
                        return;
                    }
                }

                if (confirmation == "CANCEL")
                {
                    facts["stage"] = "OwnerCancelled";
                    return;
                }

                // Recheck actual provider inventory immediately before the exact claim.
                Assert.Equal(selected.ModelDigest, await catalog.DigestAsync(selected.Model, token));
                Assert.Equal(selected.QaModelDigest, await catalog.DigestAsync(selected.QaModel, token));
                Assert.Equal(selected.ServerVersion, await catalog.ReadAsync(token));
                approvalDeadline.Token.ThrowIfCancellationRequested();
                Assert.Equal(plan.Confirmation, confirmation);
                facts["actualConsentSupplied"] = true;
                facts["stage"] = "AuthorizedQualificationAttempt";
                // Once dispatch is possible, never report execution=false just because
                // observation failed. The durable claim and cleanup fence are authority.
                facts["generatedSourceExecuted"] = null;
                await SaveAsync();
                var result = await ownerSession.ExecuteQualificationAsync(plan, confirmation, inspectorHash,
                    bridgeHash, receipts, cleanupPins, launchHash, token);
                facts["executionResult"] = result;
                facts["generatedSourceExecuted"] = result.Observation.Completed > 0;
                facts["stage"] = "IndependentCleanupReadback";
                await SaveAsync();
                await using (var db = await contexts.CreateDbContextAsync(token))
                {
                    var cleanup = await db.NativeCleanupReceipts.AsNoTracking().SingleAsync(r => r.AttemptId == attempt, token);
                    Assert.Equal(result.CleanupReceiptSha256, cleanup.ReceiptSha256);
                    Assert.False((await db.NativePilotAttempts.SingleAsync(a => a.AttemptId == attempt, token)).CleanupPending);
                }

                Assert.True(result.ExpectedOutcomeObserved);
                Assert.Equal(7, result.Observation.Completed);
                if (scenario == "negative-history-persistence")
                {
                    // The deliberately missing persistence is the specific negative,
                    // not just any failure. Check the fixed independent observations.
                    using var observation = JsonDocument.Parse(result.Observation.ResponseJson);
                    var cases = observation.RootElement.GetProperty("result").GetProperty("observations").GetProperty("cases");
                    Assert.False(cases.GetProperty("history_survives_page_reload").GetBoolean());
                    Assert.False(cases.GetProperty("history_survives_browser_restart").GetBoolean());
                    Assert.Equal(5, result.Observation.Passed);
                }

                facts["stage"] = "Complete";
                facts["passed"] = true;
            }
            finally
            {
                // Revocation is idempotent and never removes a possible-launch debt.
                await ownerSession.RevokeProposalAsync(proposal.Id, CancellationToken.None);
            }
        }
        catch (Exception error)
        {
            facts["failureType"] = error.GetType().FullName;
            if (error is DomainException domain)
            {
                facts["failureCode"] = domain.Error.Code;
                foreach (var key in new[] { "TransportExitCode", "TransportStdoutBytes", "TransportStderrBytes", "TransportBlockedReason" })
                {
                    if (domain.Data[key] is { } detail)
                    {
                        facts[key] = detail;
                    }
                }
            }

            throw;
        }
        finally
        {
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, previous);
            await SaveAsync();
        }
    }

    // Matching scripted approvals are permitted ONLY on this disposable fixture.
    // Neither of the retained actual candidate identities is staged or acknowledged.
    private static async Task ValidateDisposableSuccessorLifecycleAsync(NativeEvaluationBinderPins binderPins,
        string inspectorHash, string bridgeHash, IReadOnlyList<string> receipts,
        IReadOnlyDictionary<string, string> cleanupPins, string launchHash, CancellationToken token)
    {
        using var fixture = new TestHost();
        var services = fixture.Services;
        var (project, run, mapping) = await ApprovedAdvisoryFixtureAsync(fixture);
        fixture.Chat.BehavioralReviewReply = AdvisoryReply("Addressed");
        var advisory = services.GetRequiredService<BehavioralAdvisoryService>();
        var started = await advisory.StartAsync(project, mapping.Id, token);
        var completed = await services.GetRequiredService<CodingAssistant.Application.Jobs.JobRunner>()
            .WaitAsync(JobId.Parse(started.Id), token);
        Assert.Equal(CodingAssistant.Domain.Jobs.JobState.Succeeded, completed.State);
        var authority = await advisory.SealAsync(project, started.Id, token);
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        string successorProposalId;
        string successorAdmissionId;
        string predecessorAttempt;
        string successorAttempt;
        using (var session = await NativeEvaluationPlanningSession.OpenAsync(contexts,
            services.GetRequiredService<IBehavioralContractInspector>(), services.GetRequiredService<ModelDefaults>(),
            services.GetRequiredService<INativeEvaluationPlanning>(), services.GetRequiredService<INativeEvaluationInspector>(),
            TimeProvider.System, project, run, started.Id, binderPins,
            services.GetRequiredService<IBehavioralAssertionProjector>(), token))
        {
            Assert.Equal(authority.AuthoritySha256, session.Identity.CoverageAuthoritySha256);
            var original = await session.StageAsync(session.Identity.ReviewSha256, HexId.New(), token);
            await session.AcknowledgeAsync(original.Id, original.ReviewConfirmation(), token);
            var proposal = await session.ProposeAsync(original.Id, HexId.New(), token);
            predecessorAttempt = HexId.New();
            var admission = await session.PrepareAdmissionAsync(proposal.Id, HexId.New(), predecessorAttempt,
                inspectorHash, bridgeHash, receipts, token);
            var oldPlan = await session.PrepareExecutionQualificationPlanAsync(proposal.Id, admission.Id, predecessorAttempt,
                NativeQualificationExpectedOutcome.ChecksPassedNotVerified, inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token);
            await Assert.ThrowsAsync<DomainException>(() => session.PreviewSuccessorAsync(inspectorHash, bridgeHash, receipts, token));
            await session.RevokeProposalAsync(proposal.Id, token);
            var eligibility = await session.PreviewSuccessorAsync(inspectorHash, bridgeHash, receipts, token);
            Assert.Equal(admission.Id, eligibility.Binding.PredecessorAdmissionId);
            await Assert.ThrowsAsync<DomainException>(() => session.StageSuccessorAsync(eligibility,
                oldPlan.Confirmation, inspectorHash, bridgeHash, receipts, token));

            var successor = await session.StageSuccessorAsync(eligibility, eligibility.Confirmation, inspectorHash, bridgeHash, receipts, token);
            Assert.NotEqual(original.Id, successor.Id);
            Assert.Equal(original.Identity, successor.Identity);
            await Assert.ThrowsAsync<DomainException>(() => session.StageSuccessorAsync(eligibility,
                eligibility.Confirmation, inspectorHash, bridgeHash, receipts, token));
            await Assert.ThrowsAsync<DomainException>(() => session.StageAsync(session.Identity.ReviewSha256, HexId.New(), token));
            await Assert.ThrowsAsync<DomainException>(() => session.AcknowledgeAsync(successor.Id, original.ReviewConfirmation(), token));
            await session.AcknowledgeAsync(successor.Id, eligibility.ReviewConfirmation(session.Identity), token);
            var newProposal = await session.ProposeAsync(successor.Id, HexId.New(), token);
            successorProposalId = newProposal.Id;
            Assert.NotEqual(proposal.Id, newProposal.Id);
            await Assert.ThrowsAsync<DomainException>(() => session.PrepareAdmissionAsync(newProposal.Id, HexId.New(), predecessorAttempt,
                inspectorHash, bridgeHash, receipts, token));
            successorAttempt = HexId.New();
            var newAdmission = await session.PrepareAdmissionAsync(newProposal.Id, HexId.New(), successorAttempt,
                inspectorHash, bridgeHash, receipts, token);
            successorAdmissionId = newAdmission.Id;
            Assert.NotEqual(admission.Id, newAdmission.Id);
            var newPlan = await session.PrepareExecutionQualificationPlanAsync(newProposal.Id, newAdmission.Id, successorAttempt,
                oldPlan.Preflight.ExpectedOutcome, inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token);
            Assert.NotEqual(oldPlan.ExecutionPlanSha256, newPlan.ExecutionPlanSha256);
            Assert.Equal(oldPlan.Preflight.Identity, newPlan.Preflight.Identity);
            Assert.Throws<DomainException>(() => newPlan.RequireExact(newPlan, oldPlan.Confirmation));
            Assert.Equal(newPlan, await session.PrepareExecutionQualificationPlanAsync(newProposal.Id, newAdmission.Id, successorAttempt,
                oldPlan.Preflight.ExpectedOutcome, inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token));
            await using var db = await contexts.CreateDbContextAsync(token);
            var approval = Assert.Single(await db.ActivityEvents.AsNoTracking().Where(e => e.ReferenceType == "NativeQualificationSuccessor").ToListAsync(token));
            Assert.Equal(successor.Id, approval.ReferenceId);
            Assert.Empty(await db.NativeDispatchObligations.ToListAsync(token));
            Assert.False(await db.ActivityEvents.AnyAsync(e => e.ReferenceType == "NativeQualificationExecution", token));
            // Tamper only this fixture: a generation hash alone is not authorization.
            await db.ActivityEvents.Where(e => e.Sequence == approval.Sequence).ExecuteDeleteAsync(token);
            await Assert.ThrowsAsync<DomainException>(() => session.PrepareExecutionQualificationPlanAsync(newProposal.Id,
                newAdmission.Id, successorAttempt, oldPlan.Preflight.ExpectedOutcome, inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token));
        }

        await EfNativeEvaluationLedger.RecoverAsync(contexts, TimeProvider.System, token);
        await using var recovered = await contexts.CreateDbContextAsync(token);
        Assert.Equal(NativeEvaluationProposalState.Interrupted,
            (await recovered.NativeExecutionProposals.SingleAsync(p => p.Id == successorProposalId, token)).State);
        Assert.Equal(NativePilotAdmissionState.Interrupted,
            (await recovered.NativePilotAdmissions.SingleAsync(a => a.Id == successorAdmissionId, token)).State);
        Assert.False((await recovered.NativePilotAttempts.SingleAsync(a => a.AttemptId == predecessorAttempt, token)).CleanupPending);
        Assert.False((await recovered.NativePilotAttempts.SingleAsync(a => a.AttemptId == successorAttempt, token)).CleanupPending);
        Assert.Empty(await recovered.NativeDispatchObligations.ToListAsync(token));
        Assert.Empty(await recovered.NativeCleanupReceipts.ToListAsync(token));
    }

    private sealed class QualificationNoInferenceFactory : IChatClientFactory
    {
        public IChatClient Create(string model, AgentPurpose purpose) =>
            throw new InvalidOperationException("Inference is not admitted in the native qualification owner session.");
    }
}
