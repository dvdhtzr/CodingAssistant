using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    [Fact]
    public async Task Actual_pinned_native_admission_reuses_coverage_session_lease_and_remains_closed()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_NATIVE_ADMISSION_QUALIFICATION") != "1" &&
            Environment.GetEnvironmentVariable("CA_V8_QUALIFICATION_PREFLIGHT") != "1" &&
            Environment.GetEnvironmentVariable("CA_V8_QUALIFICATION_CLAIM") != "1" &&
            Environment.GetEnvironmentVariable("CA_V8_QUALIFICATION_ADAPTER") != "1" &&
            Environment.GetEnvironmentVariable("CA_V8_QUALIFICATION_PIPE_PROBE") != "1")
        {
            Assert.Skip("Explicit Windows metadata-only native admission qualification.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing qualification input: " + key);
        var root = Required("CA_V8_REPO");
        var report = Required("CA_V8_REPORT");
        var receipts = Required("CODINGASSISTANT_TEST_PILOT_RECEIPTS").Split(';');
        Assert.Equal(10, receipts.Length);
        Assert.Equal(10, receipts.Distinct(StringComparer.Ordinal).Count());
        string Hash(string file) => Sha256Hex.Of(File.ReadAllBytes(file)).Value;
        var pins = new NativeEvaluationBinderPins(root, Required("CA_V8_NODE"), Required("CA_V8_NODE_SHA256"),
            Required("CA_V8_DOCKER"), Required("CA_V8_DOCKER_SHA256"),
            EvaluationBinderPins.PilotFiles.ToDictionary(name => name, name => Hash(Path.Combine(root, name)), StringComparer.Ordinal),
            Required("CA_V8_RECEIPT_NAME"), Required("CA_V8_RECEIPT_SHA256"));
        var inspectorHash = Hash(Path.Combine(root, PilotInspectorBinding.InspectorPath));
        var bridgeHash = Hash(Path.Combine(root, PilotInspectorBinding.BridgePath));
        var previous = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
        var timer = Stopwatch.StartNew();
        var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        var facts = new Dictionary<string, object?>
        {
            ["passed"] = false,
            ["commit"] = Required("CA_V8_COMMIT"),
            ["classification"] = "OWNER_LOCAL_METADATA_ONLY_NATIVE_ADMISSION",
            ["stage"] = "Setup",
            ["trustedReceiptName"] = pins.ReceiptName,
            ["historicalReceiptNames"] = receipts,
            ["actualInferenceRequested"] = false,
            ["executionEnabled"] = false,
            ["runtimeQualified"] = false,
            ["productAccepted"] = false,
        };
        async Task SaveAsync()
        {
            facts["elapsedMs"] = timer.ElapsedMilliseconds;
            await File.WriteAllTextAsync(report + ".tmp", JsonSerializer.Serialize(facts, wire), CancellationToken.None);
            File.Move(report + ".tmp", report, overwrite: true);
        }

        var failed = false;
        try
        {
            await SaveAsync();
            if (Environment.GetEnvironmentVariable("CA_V8_QUALIFICATION_PIPE_PROBE") == "1")
            {
                // Diagnostic-only: same real pinned bridge and native process boundary,
                // without constructing a TestHost, performing inference or invoking Docker.
                facts["classification"] = "OWNER_LOCAL_PIPE_PROBE_NO_CANDIDATE_LAUNCH";
                facts["stage"] = "PipePositive";
                await SaveAsync();
                var binder = NativeEvaluationBinderRequest.PrepareInspection(pins);
                var pilot = binder.PreparePilotInspector(inspectorHash, bridgeHash, receipts);
                var probeCleanupPins = NativeCleanupObservationPins.RequiredFiles.Except(EvaluationBinderPins.PilotFiles, StringComparer.Ordinal)
                    .Append(NativeActiveCleanupRequest.ScriptPath).ToDictionary(name => name, name => Hash(Path.Combine(root, name)),
                        StringComparer.Ordinal);
                var launch = new NativeQualificationLaunchPins(
                    new NativeQualificationPins(binder, pilot, binder.PrepareQualificationCleanupPins(probeCleanupPins)),
                    Hash(Path.Combine(root, NativeQualificationLaunchPins.ScriptPath)));
                await NativePreviewJob.ProbeQualificationOwnerAsync(launch, Token);
                facts["ownerPipeProbePassed"] = true;
                facts["stage"] = "PipeForeignClient";
                await SaveAsync();
                await NativePreviewJob.ProbeQualificationForeignClientRefusedAsync(launch, Token);
                facts["foreignClientRefused"] = true;
                facts["generatedSourceExecuted"] = false;
                facts["actualConsentSupplied"] = false;
                facts["stage"] = "Complete";
                facts["passed"] = true;
                return;
            }

            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, JsonSerializer.Serialize(pins, wire));
            using var local = new TestHost();
            var services = local.Services;
            var (project, run, mapping) = await ApprovedAdvisoryFixtureAsync(local);
            // Scripted QA is explicit here. Actual QA and the versioned authority were independently
            // qualified by PR #325; this test qualifies only the new real metadata transport seam.
            local.Chat.BehavioralReviewReply = AdvisoryReply("Addressed");
            var advisory = services.GetRequiredService<BehavioralAdvisoryService>();
            var start = await advisory.StartAsync(project, mapping.Id, Token);
            var completed = await services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(start.Id), Token)
                .WaitAsync(TimeSpan.FromMinutes(10), Token);
            Assert.Equal(JobState.Succeeded, completed.State);
            Assert.Equal(7, local.Chat.BehavioralReviewCalls);
            var authority = await advisory.SealAsync(project, start.Id, Token);
            facts["authoritySha256"] = authority.AuthoritySha256;
            facts["stage"] = "PinnedPlanning";
            await SaveAsync();
            var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            using var session = await NativeEvaluationPlanningSession.OpenAsync(contexts,
                services.GetRequiredService<IBehavioralContractInspector>(), services.GetRequiredService<ModelDefaults>(),
                services.GetRequiredService<INativeEvaluationPlanning>(), services.GetRequiredService<INativeEvaluationInspector>(),
                TimeProvider.System, project, run, start.Id, pins,
                services.GetRequiredService<IBehavioralAssertionProjector>(), Token);
            Assert.Equal(authority.AuthoritySha256, session.Identity.CoverageAuthoritySha256);
            var staged = await session.StageAsync(session.Identity.ReviewSha256, HexId.New(), Token);
            await session.AcknowledgeAsync(staged.Id, "REVIEW EVALUATION " + session.Identity.ReviewSha256, Token);
            var proposal = await session.ProposeAsync(staged.Id, HexId.New(), Token);
            var requestId = HexId.New();
            var attempt = HexId.New();
            facts["stage"] = "PinnedTransport";
            await SaveAsync();
            await Assert.ThrowsAsync<DomainException>(() => session.PrepareAdmissionAsync(proposal.Id, requestId, attempt,
                inspectorHash, bridgeHash, receipts[..9], Token));
            await Assert.ThrowsAsync<DomainException>(() => session.PrepareAdmissionAsync(proposal.Id, requestId, attempt,
                new string('0', 64), bridgeHash, receipts, Token));
            await Assert.ThrowsAsync<DomainException>(() => session.PrepareAdmissionAsync(proposal.Id, requestId, attempt,
                inspectorHash, bridgeHash, [pins.ReceiptName, .. receipts.Skip(1)], Token));
            var admission = await session.PrepareAdmissionAsync(proposal.Id, requestId, attempt, inspectorHash, bridgeHash, receipts, Token);
            Assert.Equal(NativePilotAdmissionState.Prepared, admission.State);
            Assert.Equal(attempt, admission.AttemptId);
            Assert.False(admission.ExecutionEnabled);
            Assert.False(admission.RuntimeQualified);
            facts["admissionId"] = admission.Id;
            facts["consentSha256"] = admission.ConsentSha256;
            facts["transportSha256"] = admission.TransportSha256;
            facts["historicalBindingSha256"] = admission.HistoricalBindingSha256;
            facts["historicalEvidenceSha256"] = admission.HistoricalEvidenceSha256;
            facts["stage"] = "ExactReplayAndClosedAuthorization";
            await SaveAsync();
            var replay = await session.PrepareAdmissionAsync(proposal.Id, requestId, attempt, inspectorHash, bridgeHash, receipts, Token);
            Assert.Equal(admission.Id, replay.Id);
            var blocked = await Assert.ThrowsAsync<DomainException>(() => session.AuthorizeAdmissionClosedAsync(proposal.Id,
                admission.Id, attempt, "AUTHORIZE PILOT " + admission.ConsentSha256, inspectorHash, bridgeHash, receipts, Token));
            Assert.Equal(ErrorCode.EvaluationRuntimeUnqualified, blocked.Error);
            facts["closedAuthorization"] = blocked.Error.Code;
            var claim = Environment.GetEnvironmentVariable("CA_V8_QUALIFICATION_CLAIM") == "1";
            var adapter = Environment.GetEnvironmentVariable("CA_V8_QUALIFICATION_ADAPTER") == "1";
            var preflight = Environment.GetEnvironmentVariable("CA_V8_QUALIFICATION_PREFLIGHT") == "1" || claim || adapter;
            NativeQualificationPlan? qualificationPlan = null;
            IReadOnlyDictionary<string, string>? qualificationCleanupPins = null;
            if (preflight)
            {
                facts["stage"] = "ExactQualificationPreflight";
                await SaveAsync();
                var cleanupPins = NativeCleanupObservationPins.RequiredFiles.Except(EvaluationBinderPins.PilotFiles, StringComparer.Ordinal)
                    .Append(NativeActiveCleanupRequest.ScriptPath).ToDictionary(name => name, name => Hash(Path.Combine(root, name)),
                        StringComparer.Ordinal);
                var plan = await session.PrepareQualificationPlanAsync(proposal.Id, admission.Id, attempt,
                    NativeQualificationExpectedOutcome.ChecksPassedNotVerified, inspectorHash, bridgeHash, receipts, cleanupPins, Token);
                Assert.Equal(authority.AuthoritySha256, plan.Identity.CoverageAuthoritySha256);
                Assert.Equal(admission.ConsentSha256, plan.ConsentSha256);
                Assert.Equal(admission.TransportSha256, plan.TransportSha256);
                Assert.True(Sha256Hex.IsValid(plan.PlanSha256));
                Assert.True(Sha256Hex.IsValid(plan.RecoveryIdentitySha256));
                Assert.False(plan.AdapterLaunchAvailable);
                Assert.False(plan.ExecutionEnabled);
                Assert.False(plan.RuntimeQualified);
                Assert.False(plan.ProductAccepted);
                var mismatch = plan with { ExpectedOutcome = NativeQualificationExpectedOutcome.TestsFailed };
                Assert.NotEqual(plan.PlanSha256, mismatch.PlanSha256);
                Assert.Throws<DomainException>(() => plan.RequireExact(mismatch, plan.Confirmation));
                Assert.Equal(ErrorCode.PilotAdmissionConfirmationRequired, (await Assert.ThrowsAsync<DomainException>(() =>
                    session.ValidateQualificationConfirmationClosedAsync(plan, "AUTHORIZE PILOT " + admission.ConsentSha256,
                        inspectorHash, bridgeHash, receipts, cleanupPins, Token))).Error);
                Assert.Equal(ErrorCode.EvaluationExecutionAdapterNotQualified, (await Assert.ThrowsAsync<DomainException>(() =>
                    session.ValidateQualificationConfirmationClosedAsync(plan, plan.Confirmation,
                        inspectorHash, bridgeHash, receipts, cleanupPins, Token))).Error);
                var wrongCleanup = new Dictionary<string, string>(cleanupPins, StringComparer.Ordinal);
                wrongCleanup[NativeActiveCleanupRequest.ScriptPath] = new string('0', 64);
                await Assert.ThrowsAsync<DomainException>(() => session.PrepareQualificationPlanAsync(proposal.Id, admission.Id,
                    attempt, plan.ExpectedOutcome, inspectorHash, bridgeHash, receipts, wrongCleanup, Token));
                qualificationPlan = plan;
                qualificationCleanupPins = cleanupPins;
                facts["preflight"] = plan;
                facts["confirmationStillClosed"] = true;
                facts["classification"] = "OWNER_LOCAL_QUALIFICATION_PREFLIGHT_NO_LAUNCH";
                await SaveAsync();
            }

            if (adapter && qualificationPlan is not null && qualificationCleanupPins is not null)
            {
                facts["stage"] = "OwnerPipeAndExecutableConsent";
                await SaveAsync();
                var launchHash = Hash(Path.Combine(root, NativeQualificationLaunchPins.ScriptPath));
                var executable = await session.PrepareExecutionQualificationPlanAsync(proposal.Id, admission.Id, attempt,
                    qualificationPlan.ExpectedOutcome, inspectorHash, bridgeHash, receipts, qualificationCleanupPins,
                    launchHash, Token);
                facts["fullTransportProbePassed"] = true;
                Assert.Equal(qualificationPlan, executable.Preflight);
                Assert.True(Sha256Hex.IsValid(executable.ExecutionPlanSha256));
                Assert.True(Sha256Hex.IsValid(executable.LaunchBindingSha256));
                Assert.True(Sha256Hex.IsValid(executable.TransportRequestSha256));
                Assert.False(executable.ProductionExecutionEnabled);
                Assert.False(executable.RuntimeQualified);
                Assert.False(executable.ProductAccepted);
                Assert.NotEqual(qualificationPlan.Confirmation, executable.Confirmation);
                await Assert.ThrowsAsync<DomainException>(() => session.ProbeQualificationOwnerAsync(inspectorHash, bridgeHash,
                    receipts, qualificationCleanupPins, new string('0', 64), Token));
                await session.ProbeQualificationOwnerAsync(inspectorHash, bridgeHash, receipts, qualificationCleanupPins,
                    launchHash, Token);

                // Neither prior confirmation is an executable authorization. Never provide
                // executable.Confirmation to the execution method in this test.
                foreach (var forbidden in new[] { qualificationPlan.Confirmation,
                    new NativeQualificationClaimPreview(qualificationPlan).Confirmation, "AUTHORIZE PILOT " + admission.ConsentSha256 })
                {
                    var refused = await Assert.ThrowsAsync<DomainException>(() => session.ExecuteQualificationAsync(executable,
                        forbidden, inspectorHash, bridgeHash, receipts, qualificationCleanupPins, launchHash, Token));
                    Assert.Equal(ErrorCode.PilotAdmissionConfirmationRequired, refused.Error);
                }

                var changed = executable with { LaunchBindingSha256 = new string('0', 64) };
                var stale = await Assert.ThrowsAsync<DomainException>(() => session.ExecuteQualificationAsync(changed,
                    qualificationPlan.Confirmation, inspectorHash, bridgeHash, receipts, qualificationCleanupPins, launchHash, Token));
                Assert.Equal(ErrorCode.PilotAdmissionNotCurrent, stale.Error);
                await using (var beforeDispatch = await contexts.CreateDbContextAsync(Token))
                {
                    Assert.Empty(await beforeDispatch.NativeDispatchObligations.ToListAsync(Token));
                    Assert.Empty(await beforeDispatch.NativeCleanupReceipts.ToListAsync(Token));
                    Assert.False(await beforeDispatch.ActivityEvents.AnyAsync(e => e.ReferenceType == "NativeQualificationExecution", Token));
                    Assert.False((await beforeDispatch.NativePilotAttempts.SingleAsync(a => a.AttemptId == attempt, Token)).CleanupPending);
                }

                VerifyQualificationObservationControls(executable);
                facts["classification"] = "OWNER_LOCAL_QUALIFICATION_ADAPTER_NO_CANDIDATE_LAUNCH";
                facts["executionPlan"] = executable;
                facts["ownerPipeProbePassed"] = true;
                facts["foreignClientRefused"] = true;
                facts["priorConsentRefused"] = true;
                facts["changedPlanRefused"] = true;
                facts["observationControlsPassed"] = true;
                facts["actualConsentSupplied"] = false;
                await SaveAsync();
            }

            if (claim && qualificationPlan is not null && qualificationCleanupPins is not null)
            {
                facts["stage"] = "DurableClaimRehearsal";
                await SaveAsync();
                var preview = new NativeQualificationClaimPreview(qualificationPlan);
                await Assert.ThrowsAsync<DomainException>(() => session.RehearseQualificationClaimAsync(preview,
                    qualificationPlan.Confirmation, inspectorHash, bridgeHash, receipts, qualificationCleanupPins, Token));
                var altered = new NativeQualificationClaimPreview(qualificationPlan with
                {
                    ExpectedOutcome = NativeQualificationExpectedOutcome.TestsFailed,
                });
                await Assert.ThrowsAsync<DomainException>(() => session.RehearseQualificationClaimAsync(altered,
                    preview.Confirmation, inspectorHash, bridgeHash, receipts, qualificationCleanupPins, Token));
                await using (var before = await contexts.CreateDbContextAsync(Token))
                {
                    Assert.Empty(await before.NativeDispatchObligations.ToListAsync(Token));
                    Assert.False((await before.NativePilotAttempts.SingleAsync(a => a.AttemptId == attempt, Token)).CleanupPending);
                    Assert.False(await before.ActivityEvents.AnyAsync(e => e.ReferenceType == "NativeQualificationClaimRehearsal", Token));
                }

                // This database is disposable and no bridge is launched. The rehearsal consumes
                // its attempt and intentionally does not manufacture a cleanup receipt.
                var receipt = await session.RehearseQualificationClaimAsync(preview, preview.Confirmation,
                    inspectorHash, bridgeHash, receipts, qualificationCleanupPins, Token);
                Assert.Equal(preview.ClaimSha256, receipt.ClaimSha256);
                Assert.Equal(qualificationPlan.RecoveryIdentitySha256, receipt.RecoveryIdentitySha256);
                Assert.False(receipt.ExecutionEnabled);
                await session.VerifyQualificationClaimReceiptAsync(preview, receipt, inspectorHash, bridgeHash, receipts,
                    qualificationCleanupPins, Token);
                await Assert.ThrowsAsync<DomainException>(() => session.RehearseQualificationClaimAsync(preview,
                    preview.Confirmation, inspectorHash, bridgeHash, receipts, qualificationCleanupPins, Token));
                await Assert.ThrowsAsync<DomainException>(() => session.VerifyQualificationClaimReceiptAsync(preview,
                    receipt with { ClaimSha256 = new string('0', 64) }, inspectorHash, bridgeHash, receipts,
                    qualificationCleanupPins, Token));
                await session.RevokeProposalAsync(proposal.Id, Token);
                await Assert.ThrowsAsync<DomainException>(() => session.VerifyQualificationClaimReceiptAsync(preview,
                    receipt, inspectorHash, bridgeHash, receipts, qualificationCleanupPins, Token));
                await using var after = await contexts.CreateDbContextAsync(Token);
                var durable = Assert.Single(await after.NativeDispatchObligations.ToListAsync(Token));
                Assert.Equal(qualificationPlan.RecoveryIdentitySha256, durable.IdentitySha256);
                Assert.Equal(NativeDispatchObligationState.Interrupted, durable.State);
                Assert.True((await after.NativePilotAttempts.SingleAsync(a => a.AttemptId == attempt, Token)).CleanupPending);
                Assert.Empty(await after.NativeCleanupReceipts.ToListAsync(Token));
                Assert.Equal(1, await after.ActivityEvents.CountAsync(e => e.ReferenceType == "NativeQualificationClaimRehearsal", Token));
                facts["classification"] = "DISPOSABLE_QUALIFICATION_CLAIM_REHEARSAL_NO_LAUNCH";
                facts["claimReceipt"] = receipt;
                facts["replayBlocked"] = true;
                facts["revokedClaimBlocked"] = true;
                facts["cleanupDebtRetained"] = true;
                facts["generatedSourceExecuted"] = false;
                facts["dispatchObligationCount"] = 1;
                facts["stage"] = "Complete";
                facts["passed"] = true;
                return;
            }

            facts["stage"] = "Revocation";
            await SaveAsync();
            var mappingStore = services.GetRequiredService<IBehavioralMappingStore>();
            await mappingStore.RevokeAsync(project, mapping.Id, "REVOKE COVERAGE MAPPING " + mapping.Id, Token);
            await Assert.ThrowsAsync<DomainException>(() => session.AuthorizeAdmissionClosedAsync(proposal.Id,
                admission.Id, attempt, "AUTHORIZE PILOT " + admission.ConsentSha256, inspectorHash, bridgeHash, receipts, Token));
            if (qualificationPlan is not null && qualificationCleanupPins is not null)
            {
                var revoked = await Assert.ThrowsAsync<DomainException>(() => session.ValidateQualificationConfirmationClosedAsync(
                    qualificationPlan, qualificationPlan.Confirmation, inspectorHash, bridgeHash, receipts,
                    qualificationCleanupPins, Token));
                Assert.NotEqual(ErrorCode.EvaluationExecutionAdapterNotQualified, revoked.Error);
                facts["revokedQualificationBlocked"] = true;
            }

            if (adapter && qualificationPlan is not null && qualificationCleanupPins is not null)
            {
                await Assert.ThrowsAsync<DomainException>(() => session.PrepareExecutionQualificationPlanAsync(proposal.Id,
                    admission.Id, attempt, qualificationPlan.ExpectedOutcome, inspectorHash, bridgeHash, receipts,
                    qualificationCleanupPins, Hash(Path.Combine(root, NativeQualificationLaunchPins.ScriptPath)), Token));
                facts["revokedExecutablePlanRefused"] = true;
            }

            await session.RevokeProposalAsync(proposal.Id, Token);
            await using var db = await contexts.CreateDbContextAsync(Token);
            var saved = await db.NativePilotAdmissions.SingleAsync(a => a.Id == admission.Id, Token);
            Assert.Equal(NativePilotAdmissionState.Revoked, saved.State);
            var reserved = await db.NativePilotAttempts.SingleAsync(a => a.AttemptId == attempt, Token);
            Assert.False(reserved.Historical);
            Assert.False(reserved.CleanupPending);
            Assert.Empty(await db.NativeDispatchObligations.ToListAsync(Token));
            Assert.Empty(await db.NativeCleanupReceipts.ToListAsync(Token));
            facts["revokedMappingBlocked"] = true;
            facts["admissionState"] = saved.State.ToString();
            facts["generatedSourceExecuted"] = false;
            facts["dispatchObligationCount"] = 0;
            facts["stage"] = "Complete";
            facts["passed"] = true;
        }
        catch (Exception error)
        {
            failed = true;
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
                if (domain.Data["QualificationOwnershipPredicate"] is string predicate)
                {
                    facts["ownershipPredicate"] = predicate;
                    facts["ownershipDetail"] = domain.Data["QualificationOwnershipDetail"];
                }
            }

            throw;
        }
        finally
        {
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, previous);
            try
            {
                await SaveAsync();
            }
            catch (Exception error) when (failed)
            {
                Console.Error.WriteLine("Qualification report write failed: " + error.GetType().Name);
            }
        }
    }
}
