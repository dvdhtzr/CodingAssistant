using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    // Disposable fixture only. Synthetic authorization is test data, not owner consent
    // or a launch capability. Rehearsal does not dispatch generated source.
    private static async Task ValidateDisposableMissingJournalRecoveryAsync(NativeEvaluationBinderPins binderPins,
        string inspectorHash, string bridgeHash, IReadOnlyList<string> receipts,
        IReadOnlyDictionary<string, string> cleanupPins, string launchHash, string observerHash,
        Func<string, Task> checkpoint, CancellationToken token)
    {
        using var fixture = new TestHost();
        var services = fixture.Services;
        var (project, run, mapping) = await ApprovedAdvisoryFixtureAsync(fixture);
        fixture.Chat.BehavioralReviewReply = AdvisoryReply("Addressed");
        var advisory = services.GetRequiredService<BehavioralAdvisoryService>();
        var started = await advisory.StartAsync(project, mapping.Id, token);
        var completed = await services.GetRequiredService<CodingAssistant.Application.Jobs.JobRunner>().WaitAsync(JobId.Parse(started.Id), token);
        Assert.Equal(CodingAssistant.Domain.Jobs.JobState.Succeeded, completed.State);
        await advisory.SealAsync(project, started.Id, token);
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        string interruptedAttempt;
        string freshAttempt;
        string freshReview;
        using (var session = await NativeEvaluationPlanningSession.OpenAsync(contexts,
            services.GetRequiredService<IBehavioralContractInspector>(), services.GetRequiredService<ModelDefaults>(),
            services.GetRequiredService<INativeEvaluationPlanning>(), services.GetRequiredService<INativeEvaluationInspector>(),
            TimeProvider.System, project, run, started.Id, binderPins,
            services.GetRequiredService<IBehavioralAssertionProjector>(), token))
        {
            await checkpoint("OriginalPlanning");
            var original = await session.StageAsync(session.Identity.ReviewSha256, HexId.New(), token);
            await session.AcknowledgeAsync(original.Id, original.ReviewConfirmation(), token);
            var originalProposal = await session.ProposeAsync(original.Id, HexId.New(), token);
            var originalAttempt = HexId.New();
            await session.PrepareAdmissionAsync(originalProposal.Id, HexId.New(), originalAttempt, inspectorHash, bridgeHash, receipts, token);
            await session.RevokeProposalAsync(originalProposal.Id, token);
            var successor = await session.PreviewSuccessorAsync(inspectorHash, bridgeHash, receipts, token);
            var reviewed = await session.StageSuccessorAsync(successor, successor.Confirmation, inspectorHash, bridgeHash, receipts, token);
            await session.AcknowledgeAsync(reviewed.Id, reviewed.ReviewConfirmation(), token);
            var proposal = await session.ProposeAsync(reviewed.Id, HexId.New(), token);
            interruptedAttempt = HexId.New();
            var admission = await session.PrepareAdmissionAsync(proposal.Id, HexId.New(), interruptedAttempt,
                inspectorHash, bridgeHash, receipts, token);
            await checkpoint("FailedSuccessorFullTransportProbe");
            var failed = await session.PrepareExecutionQualificationPlanAsync(proposal.Id, admission.Id, interruptedAttempt,
                NativeQualificationExpectedOutcome.ChecksPassedNotVerified, inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token);
            await checkpoint("DisposableClaimRehearsal");
            var rehearsal = new NativeQualificationClaimPreview(failed.Preflight);
            await session.RehearseQualificationClaimAsync(rehearsal, rehearsal.Confirmation,
                inspectorHash, bridgeHash, receipts, cleanupPins, token);
            await session.RevokeProposalAsync(proposal.Id, token);
            await Assert.ThrowsAsync<DomainException>(() => session.PreviewMissingJournalAsync(failed, inspectorHash, bridgeHash,
                receipts, cleanupPins, observerHash, token));

            await using (var db = await contexts.CreateDbContextAsync(token))
            await using (var tx = await db.Database.BeginTransactionAsync(token))
            {
                Assert.Equal(1, await db.ActivityEvents.Where(e => e.ReferenceType == "NativeQualificationClaimRehearsal" &&
                    e.ReferenceId == interruptedAttempt).ExecuteDeleteAsync(token));
                var now = DateTimeOffset.UtcNow;
                var receipt = NativeQualificationExecutionReceipt.Create(failed, now);
                db.ActivityEvents.Add(ActivityEvent.Create(project, "NativeQualificationExecutionAuthorized", now,
                    new ActivityDetails(ActivityActor.HumanOwner, ReferenceType: "NativeQualificationExecution",
                        ReferenceId: interruptedAttempt, SourceSha256: session.Identity.SourceFingerprint,
                        PayloadJson: JsonSerializer.Serialize(receipt, new JsonSerializerOptions(JsonSerializerDefaults.Web)))));
                await db.SaveChangesAsync(token);
                await tx.CommitAsync(token);
                Assert.Throws<DomainException>(() => NativeOwnerLease.AcquireFor(db));
            }

            await checkpoint("MissingJournalObservationAndNegativeControls");
            var plan = await session.PreviewMissingJournalAsync(failed, inspectorHash, bridgeHash, receipts, cleanupPins, observerHash, token);
            Assert.False(plan.ExecutionEnabled);
            Assert.False(plan.HistoricalExecutionKnown);
            Assert.Equal(plan, await session.PreviewMissingJournalAsync(failed, inspectorHash, bridgeHash, receipts, cleanupPins, observerHash, token));
            await Assert.ThrowsAsync<DomainException>(() => session.CommitMissingJournalAndReviewAsync(failed, plan, failed.Confirmation,
                inspectorHash, bridgeHash, receipts, cleanupPins, observerHash, token));
            await Assert.ThrowsAsync<DomainException>(() => session.CommitMissingJournalAndReviewAsync(failed,
                plan with { ObserverBindingSha256 = new string('0', 64) }, plan.Confirmation,
                inspectorHash, bridgeHash, receipts, cleanupPins, observerHash, token));
            await using (var db = await contexts.CreateDbContextAsync(token))
            {
                Assert.Empty(await db.NativeMissingJournalDispositions.ToListAsync(token));
                var obligation = await db.NativeDispatchObligations.SingleAsync(token);
                Assert.Throws<DomainException>(() => NativeMissingJournalDispositionChecks.Capture(
                    plan with { ObservationJson = plan.ObservationJson.Replace("\"historicalExecutionKnown\":false", "\"historicalExecutionKnown\":true", StringComparison.Ordinal) },
                    obligation, plan.Confirmation, DateTimeOffset.UtcNow));
                Assert.True((await db.NativePilotAttempts.SingleAsync(a => a.AttemptId == interruptedAttempt, token)).CleanupPending);
            }

            await checkpoint("AtomicDispositionAndReview");
            var fresh = await session.CommitMissingJournalAndReviewAsync(failed, plan, plan.Confirmation,
                inspectorHash, bridgeHash, receipts, cleanupPins, observerHash, token);
            freshReview = fresh.Id;
            Assert.Equal(NativeEvaluationReviewState.Reviewed, fresh.State);
            Assert.NotEqual(original.Id, fresh.Id);
            Assert.NotEqual(reviewed.Id, fresh.Id);
            await Assert.ThrowsAsync<DomainException>(() => session.CommitMissingJournalAndReviewAsync(failed, plan, plan.Confirmation,
                inspectorHash, bridgeHash, receipts, cleanupPins, observerHash, token));
            var newProposal = await session.ProposeAsync(fresh.Id, HexId.New(), token);
            await Assert.ThrowsAsync<DomainException>(() => session.PrepareAdmissionAsync(newProposal.Id, HexId.New(), interruptedAttempt,
                inspectorHash, bridgeHash, receipts, token));
            freshAttempt = HexId.New();
            var newAdmission = await session.PrepareAdmissionAsync(newProposal.Id, HexId.New(), freshAttempt, inspectorHash, bridgeHash, receipts, token);
            await checkpoint("FreshGenerationFullTransportProbe");
            var newPlan = await session.PrepareExecutionQualificationPlanAsync(newProposal.Id, newAdmission.Id, freshAttempt,
                failed.Preflight.ExpectedOutcome, inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token);
            Assert.NotEqual(failed.ExecutionPlanSha256, newPlan.ExecutionPlanSha256);
            Assert.Equal(failed.Preflight.Identity, newPlan.Preflight.Identity);
            await checkpoint("StaleConsentAndTamperControls");
            await Assert.ThrowsAsync<DomainException>(() => session.ExecuteQualificationAsync(newPlan, failed.Confirmation,
                inspectorHash, bridgeHash, receipts, cleanupPins, launchHash, token));
            await using (var db = await contexts.CreateDbContextAsync(token))
            {
                var disposition = await db.NativeMissingJournalDispositions.AsNoTracking().SingleAsync(token);
                var row = db.NativeMissingJournalDispositions.Where(r => r.AttemptId == interruptedAttempt);
                await row.ExecuteUpdateAsync(s => s.SetProperty(r => r.ReceiptSha256, new string('0', 64)), token);
                await Assert.ThrowsAsync<DomainException>(() => session.CaptureTransportAsync(newProposal.Id, token));
                await row.ExecuteUpdateAsync(s => s.SetProperty(r => r.ReceiptSha256, disposition.ReceiptSha256), token);
                Assert.Empty(await db.NativeCleanupReceipts.ToListAsync(token));
                Assert.Single(await db.NativeDispatchObligations.ToListAsync(token));
                Assert.False((await db.NativePilotAttempts.SingleAsync(a => a.AttemptId == interruptedAttempt, token)).CleanupPending);
                Assert.False((await db.NativePilotAttempts.SingleAsync(a => a.AttemptId == freshAttempt, token)).CleanupPending);
            }

            await session.RevokeProposalAsync(newProposal.Id, token);
        }

        await checkpoint("RestartReadback");
        await EfNativeEvaluationLedger.RecoverAsync(contexts, TimeProvider.System, token);
        await using var reopened = await contexts.CreateDbContextAsync(token);
        var saved = await reopened.NativeMissingJournalDispositions.SingleAsync(token);
        var retained = await reopened.NativeDispatchObligations.SingleAsync(token);
        saved.RequireIntact(retained);
        Assert.Equal(interruptedAttempt, saved.AttemptId);
        Assert.Equal(NativeDispatchObligationState.Interrupted, retained.State);
        Assert.Equal(3, await reopened.NativeEvaluationReviews.CountAsync(token));
        Assert.Equal(NativeEvaluationReviewState.Reviewed, (await reopened.NativeEvaluationReviews.SingleAsync(r => r.Id == freshReview, token)).State);
        Assert.False((await reopened.NativePilotAttempts.SingleAsync(a => a.AttemptId == freshAttempt, token)).CleanupPending);
        Assert.Empty(await reopened.NativeCleanupReceipts.ToListAsync(token));
    }
}
