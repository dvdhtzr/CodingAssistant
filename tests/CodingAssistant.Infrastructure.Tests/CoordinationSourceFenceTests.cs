using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.CoordinationWorkflows;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Projects;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class CoordinationSourceFenceTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    public async Task Exact_source_confirmation_reserves_once_and_terminal_receipts_fence_continuation(int disposition)
    {
        var now = DateTimeOffset.UtcNow;
        var project = Project.Create(HexId.New(), "Coordination notes", "Keep notes offline", now);
        var interview = PlanningScenario.ApprovedInterview(project.Id, now);
        var planning = new PlanningState(project.Id, interview.ApprovedSpecification, [], []);
        var plan = PlanningScenario.ApprovedPlan(planning, now);
        var defaults = new ModelDefaults();
        var models = new LocalCatalog(defaults);
        var roleModels = new RoleModelService(db.Get<IProjectStore>(), db.Get<IRoleModelStore>(), models,
            new UnusedInheritance(), defaults, TimeProvider.System);
        var authority = new CoordinationSourceAuthorityService(db.Get<ICoordinationSourceExecutionStore>(),
            roleModels, models);
        CoordinationModel[] pins =
        [
            new(AgentRole.SoftwareEngineer, defaults.Coder, models.Digests[defaults.Coder]!),
            new(AgentRole.LeadSoftwareEngineer, defaults.Reviewer, models.Digests[defaults.Reviewer]!),
            new(AgentRole.QaEngineer, defaults.Qa, models.Digests[defaults.Qa]!),
        ];
        var lifecycle = new EfCoordinationPlanningLifecycleStore(db.Contexts, TimeProvider.System);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.Projects.Add(project);
            context.AddRange(interview.Added);
            context.AddRange(planning.Added);
            await context.SaveChangesAsync(Token);
        }

        var grantView = await lifecycle.PreviewSourceGrantAsync(project.Id, pins, now.AddHours(1), Token);
        var grant = CoordinationGrant.Propose(grantView.Binding);
        Assert.Equal(grant.BindingSha256, grantView.BindingSha256);
        await Assert.ThrowsAsync<DomainException>(() => lifecycle.PreviewAsync(project.Id, pins, now.AddHours(1), Token));

        var store = new EfEngineeringStore(db.Contexts);
        await Assert.ThrowsAsync<DomainException>(() => store.PreviewCoordinatedSourceAsync(project.Id,
            grant.Id, 1, grant.BindingSha256, pins, now, Token));
        var approve = new CoordinationGrantDecision(grant.Id, 1, grant.BindingSha256,
            "APPROVE COORDINATION " + grant.BindingSha256);
        var approved = await lifecycle.ApproveSourceGrantAsync(project.Id, approve, pins, Token);
        now = DateTimeOffset.UtcNow;
        Assert.Equal(CoordinationGrantState.Approved, approved.State);
        var initialIdentity = new CoordinationSourceWakeIdentity(project.Id, grant.Id, grant.Revision,
            grant.BindingSha256, approved.State, grant.ExpiresUtc);
        Assert.Equal("AwaitingSourceConfirmation",
            (await lifecycle.AdvanceSourceAsync(initialIdentity, pins, Token)).Disposition);
        Assert.Empty((await lifecycle.ReconcileAsync(project.Id, CoordinationPhase.SourceAndReview, grant.Id, Token)).Entries);

        CoordinationModel[] changed = [.. pins];
        changed[2] = changed[2] with { Digest = Sha256Hex.Of("changed QA model").Value };
        await Assert.ThrowsAsync<DomainException>(() => store.PreviewCoordinatedSourceAsync(project.Id,
            grant.Id, 1, grant.BindingSha256, changed, now, Token));
        var preview = await store.PreviewCoordinatedSourceAsync(project.Id, grant.Id, 1,
            grant.BindingSha256, pins, now, Token);
        await Assert.ThrowsAsync<DomainException>(() => store.ReserveCoordinatedSourceAsync(project.Id,
            grant.Id, 1, grant.BindingSha256, plan.Revision, plan.PlanSha256,
            "APPROVE COORDINATION " + grant.BindingSha256, pins, now, Token));
        await Assert.ThrowsAsync<DomainException>(() => store.AdmitAsync(project.Id,
            admission => Task.FromResult(EngineeringRunState.Admit(admission.Planning, PlanningScenario.Model, now)), Token));
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            Assert.False(await context.EngineeringRuns.AnyAsync(r => r.ProjectId == project.Id, Token));
            Assert.False(await context.Jobs.AnyAsync(j => j.ProjectId == project.Id, Token));
            Assert.False(await context.CoordinationIntents.AnyAsync(i => i.ProjectId == project.Id, Token));
        }

        var first = await ReserveAsync();
        Assert.True(first.Created);
        var duplicate = await ReserveAsync();
        Assert.False(duplicate.Created);
        Assert.Equal(first.JobId, duplicate.JobId);
        Assert.Equal(first.State.Run.Id, duplicate.State.Run.Id);
        var pendingSource = await lifecycle.AdvanceSourceAsync(initialIdentity, pins, Token);
        Assert.Equal("Pending", pendingSource.Disposition);
        Assert.False(pendingSource.Created);
        Assert.Equal(first.JobId, pendingSource.JobId);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Token);
            var job = await context.Jobs.SingleAsync(j => j.Id == first.JobId, Token);
            var request = new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256);
            var work = await EfEngineeringStore.RequireCoordinatedSourceAsync(context, request, true, pins, now, Token);
            Assert.Equal(first.State.Run.Id, work.State.Run.Id);
            await Assert.ThrowsAsync<DomainException>(() =>
                EfEngineeringStore.RequireCoordinatedSourceAsync(context, request, true, changed, now, Token));
            await Assert.ThrowsAsync<DomainException>(() =>
                EfEngineeringStore.RequireCoordinatedSourceAsync(context, request with { Attempt = 1 }, true, pins, now, Token));
            var receipt = await context.ActivityEvents.SingleAsync(e => e.ProjectId == project.Id &&
                e.Kind == "CoordinationSourceConfirmed", Token);
            Assert.Equal(ActivityActor.HumanOwner, receipt.Actor);
            Assert.Equal(ActivityOrigin.HostObservation, receipt.Origin);
            Assert.Contains(preview.AdmissionSha256, receipt.PayloadJson);
        }

        var jobStore = db.Get<IJobStore>();
        var persisted = await jobStore.FindAsync(first.JobId, Token) ?? throw new InvalidOperationException("Missing job");
        var bound = new JobContext(persisted.Id, persisted.Kind, persisted.ProjectId, persisted.Attempt,
            persisted.PayloadJson, persisted.BindingSha256);
        Assert.Equal(pins, await authority.ResolvePinsAsync(project.Id, Token));
        var readback = await authority.RequireAsync(bound, true, Token);
        Assert.Equal(grant.Id, readback.GrantId);
        Assert.Equal(first.State.Run.Id, readback.RunId);
        Assert.Equal(first.JobId.Value, readback.JobId);
        Assert.Equal(preview.AdmissionSha256, readback.AdmissionSha256);
        Assert.Equal(pins[0].Digest, readback.ModelDigest);

        models.Digests[defaults.Qa] = Sha256Hex.Of("replacement QA digest").Value;
        await Assert.ThrowsAsync<DomainException>(() => authority.RequireAsync(bound, true, Token));
        models.Digests[defaults.Qa] = null;
        await Assert.ThrowsAsync<DomainException>(() => authority.RequireAsync(bound, true, Token));
        models.Digests[defaults.Qa] = pins[2].Digest;

        var leases = db.Get<IInferenceLeaseStore>();
        var workItemId = first.State.NextTask!.WorkItemId;
        var reference = EngineeringRunState.ReferenceFor(first.State.Run.Id, workItemId);
        var source = first.State.SourceFingerprint();
        var round = new CoordinationSourceRound(bound, readback, workItemId, source);
        var lease = InferenceLease.Start(project.Id, AgentRole.SoftwareEngineer, reference, source, pins[0].Name, now);
        await Assert.ThrowsAsync<DomainException>(() => leases.StartAsync(lease, Started(lease, "{}"), Token));
        await Assert.ThrowsAsync<DomainException>(() =>
            leases.StartCoordinatedAsync(lease, Started(lease, round.AdmissionPayload()), round, pins, Token));

        // An ordinary request that started before approval keeps its response; a new one is still refused.
        var early = InferenceLease.Start(project.Id, AgentRole.TechnicalLead, "ordinary-early", null, pins[0].Name, now);
        var late = InferenceLease.Start(project.Id, AgentRole.TechnicalLead, "ordinary-late", null, pins[0].Name, now);
        await using (var seed = await db.Contexts.CreateDbContextAsync(Token))
        {
            seed.InferenceLeases.Add(early);
            seed.InferenceLeases.Add(late);
            await seed.SaveChangesAsync(Token);
        }

        var earlyDigest = Sha256Hex.Of("early response").Value;
        early.Observe(new ResponseObservation(pins[0].Digest, pins[0].Digest, earlyDigest));
        early.Finish(InferenceLeaseState.ResponseAccepted, now.AddSeconds(1));
        Assert.True(await leases.FinishAsync(early, ActivityEvent.Create(project.Id, "OllamaResponseAccepted",
            now.AddSeconds(1), new ActivityDetails(ActivityActors.From(early.Role), ReferenceType: "OllamaRequest",
                ReferenceId: early.Id, Model: early.Model)), Token));
        var refused = InferenceLease.Start(project.Id, AgentRole.TechnicalLead, "ordinary-new", null, pins[0].Name, now);
        await Assert.ThrowsAsync<DomainException>(() => leases.StartAsync(refused, Started(refused, "{}"), Token));

        // A failed finish can close only the exact still-Active lease, once, without adopting a response.
        Assert.True(await leases.AbandonActiveAsync(late, now.AddSeconds(2), false, Token));
        Assert.False(await leases.AbandonActiveAsync(late, now.AddSeconds(3), false, Token));
        Assert.False(await leases.AbandonActiveAsync(early, now.AddSeconds(3), true, Token));
        await using (var check = await db.Contexts.CreateDbContextAsync(Token))
        {
            Assert.Equal(InferenceLeaseState.Stopped, (await check.InferenceLeases.SingleAsync(l => l.Id == late.Id, Token)).State);
            Assert.Equal(InferenceLeaseState.ResponseAccepted,
                (await check.InferenceLeases.SingleAsync(l => l.Id == early.Id, Token)).State);
        }

        persisted.Admit(now);
        await jobStore.SaveAsync(persisted, null, Token);
        persisted.Start(now);
        await jobStore.SaveAsync(persisted, null, Token);
        await Assert.ThrowsAsync<DomainException>(() => store.UpdateAsync(project.Id, first.State.Run.Id, (state, _) =>
        {
            state.StartTask(workItemId, now);
            return (true, (AtlasLedgerEntry?)null);
        }, Token));
        round = await authority.StartTaskAsync(bound with { Attempt = 1 }, readback, workItemId, Token);
        Assert.Equal(source, round.SourceSha256);
        await authority.RequireRoundAsync(round, Token);

        var staleRound = round with { SourceSha256 = Sha256Hex.Of("stale source").Value };
        await Assert.ThrowsAsync<DomainException>(() =>
            leases.StartCoordinatedAsync(lease, Started(lease, staleRound.AdmissionPayload()), staleRound, pins, Token));
        await Assert.ThrowsAsync<DomainException>(() =>
            leases.StartCoordinatedAsync(lease, Started(lease, round.AdmissionPayload()), round, changed, Token));
        await leases.StartCoordinatedAsync(lease, Started(lease, round.AdmissionPayload()), round, pins, Token);

        if (disposition is >= 11 and <= 14)
        {
            Assert.Null(await lifecycle.IdentifyWakeAsync(bound with { Attempt = 1 }, Token));
            if (disposition == 11)
            {
                var revoke = new CoordinationGrantDecision(grant.Id, 1, grant.BindingSha256,
                    "REVOKE COORDINATION " + grant.BindingSha256);
                Assert.Contains(first.JobId, await lifecycle.RevokeSourceGrantAsync(project.Id, revoke, Token));
            }
            else if (disposition == 12)
            {
                var later = new EfCoordinationPlanningLifecycleStore(db.Contexts, new FixedClock(now.AddHours(2)));
                var expired = await later.ExpireDueAsync(Token);
                Assert.Contains(project.Id, expired.Projects);
                Assert.Contains(first.JobId, expired.Jobs);
                Assert.DoesNotContain(project.Id, (await later.ExpireDueAsync(Token)).Projects);
            }
            else if (disposition == 13)
            {
                await jobStore.InterruptUnfinishedAsync(DateTimeOffset.UtcNow, Token);
                await lifecycle.RecoverAsync(Token);
            }
            else
            {
                await lifecycle.FenceCancellationAsync(first.JobId, Token);
            }

            var result = await lifecycle.ReconcileAsync(project.Id, CoordinationPhase.SourceAndReview, grant.Id, Token);
            Assert.Equal(disposition switch
            {
                11 => CoordinationGrantState.Revoked,
                12 => CoordinationGrantState.Expired,
                _ => CoordinationGrantState.Interrupted,
            }, result.Grant.State);
            Assert.False(result.MayReplay);
            Assert.False(result.SourceWriteAuthorized);
            Assert.False(result.ExecutionEnabled);
            Assert.Single(result.Entries);
            Assert.False(result.Entries[0].DurableSuccessPair);
            Assert.False(result.Entries[0].ReceiptPresent);
            await using var stopped = await db.Contexts.CreateDbContextAsync(Token);
            Assert.Equal(InferenceLeaseState.Interrupted, (await stopped.InferenceLeases.SingleAsync(
                l => l.Id == lease.Id, Token)).State);
            Assert.Equal(1, await stopped.ActivityEvents.CountAsync(e => e.ProjectId == project.Id &&
                e.Kind == "CoordinationProviderLeaseFenced" && e.ReferenceId == lease.Id, Token));
            Assert.Equal("NoApprovedGrant", (await lifecycle.AdvanceSourceAsync(initialIdentity, pins, Token)).Disposition);
            await Assert.ThrowsAsync<DomainException>(() => authority.RequireRoundAsync(round, Token));
            lease.Observe(new ResponseObservation(pins[0].Digest, pins[0].Digest, Sha256Hex.Of("late response").Value));
            lease.Finish(InferenceLeaseState.ResponseAccepted, DateTimeOffset.UtcNow);
            await Assert.ThrowsAsync<DomainException>(() => leases.FinishCoordinatedAsync(lease,
                ActivityEvent.Create(project.Id, "OllamaResponseAccepted", DateTimeOffset.UtcNow,
                    new ActivityDetails(ActivityActor.SoftwareEngineer, ReferenceType: "OllamaRequest", ReferenceId: lease.Id,
                        SourceSha256: lease.SourceSha256, Model: lease.Model)), round, pins, Token));
            if (disposition != 13)
            {
                persisted.Cancel(DateTimeOffset.UtcNow);
                await jobStore.SaveAsync(persisted, null, Token);
            }

            Assert.False((await ReserveAsync()).Created);
            Assert.Equal(1, await stopped.Jobs.CountAsync(j => j.ProjectId == project.Id, Token));
            Assert.Empty(await stopped.EngineeringSourceWrites.Where(w => w.RunId == first.State.Run.Id).ToListAsync(Token));
            return;
        }

        var competing = InferenceLease.Start(project.Id, AgentRole.SoftwareEngineer, reference, source, pins[0].Name, now);
        await Assert.ThrowsAsync<DomainException>(() =>
            leases.StartCoordinatedAsync(competing, Started(competing, round.AdmissionPayload()), round, pins, Token));

        var response = Sha256Hex.Of("fixture response").Value;
        lease.Observe(new ResponseObservation(pins[0].Digest, pins[0].Digest, response));
        lease.Finish(InferenceLeaseState.ResponseAccepted, now.AddSeconds(1));
        var accepted = ActivityEvent.Create(project.Id, "OllamaResponseAccepted", now.AddSeconds(1),
            new ActivityDetails(ActivityActor.SoftwareEngineer, ReferenceType: "OllamaRequest", ReferenceId: lease.Id,
                SourceSha256: source, Model: lease.Model));
        await Assert.ThrowsAsync<DomainException>(() => leases.FinishAsync(lease, accepted, Token));
        await Assert.ThrowsAsync<DomainException>(() => leases.FinishCoordinatedAsync(lease, accepted, round, changed, Token));
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            Assert.Equal(InferenceLeaseState.Active,
                (await context.InferenceLeases.SingleAsync(l => l.Id == lease.Id, Token)).State);
            Assert.False(await context.ActivityEvents.AnyAsync(e => e.ReferenceId == lease.Id &&
                e.Kind == "OllamaResponseAccepted", Token));
        }

        Assert.True(await leases.FinishCoordinatedAsync(lease, accepted, round, pins, Token));

        var firstResult = new EngineeringResult(new EngineeringChangeSet("Creates the notes page entry point.",
            [new EngineeringFileChange("index.html", "Browser entry point", "<!doctype html>")], []), response);
        var invocation = new CoordinationSourceInvocation(round, authority);
        var ledger = new NoGraphLedger();
        await Assert.ThrowsAsync<DomainException>(() => authority.CommitTaskAsync(invocation, firstResult, null, ledger, Token));
        invocation.Accept(new AcceptedAgentReply("fixture response", lease.Id, pins[0].Digest, response));
        await Assert.ThrowsAsync<DomainException>(() => authority.CommitTaskAsync(invocation,
            firstResult with { ResponseSha256 = Sha256Hex.Of("substituted answer").Value }, null, ledger, Token));
        models.Digests[defaults.Qa] = changed[2].Digest;
        await Assert.ThrowsAsync<DomainException>(() => authority.CommitTaskAsync(invocation, firstResult, null, ledger, Token));
        models.Digests[defaults.Qa] = pins[2].Digest;
        await authority.CommitTaskAsync(invocation, firstResult, null, ledger, Token);
        await Assert.ThrowsAsync<DomainException>(() => authority.CommitTaskAsync(invocation, firstResult, null, ledger, Token));
        await Assert.ThrowsAsync<DomainException>(() => authority.FinishAsync(round.Job, readback, Token));

        if (disposition != 0)
        {
            var second = await authority.StartTaskAsync(round.Job, readback, "note-storage", Token);
            var secondLease = InferenceLease.Start(project.Id, AgentRole.SoftwareEngineer, second.ReferenceId,
                second.SourceSha256, pins[0].Name, DateTimeOffset.UtcNow);
            var secondResponse = Sha256Hex.Of("second fixture response").Value;
            await leases.StartCoordinatedAsync(secondLease, Started(secondLease, second.AdmissionPayload()), second, pins, Token);
            secondLease.Observe(new ResponseObservation(pins[0].Digest, pins[0].Digest, secondResponse));
            secondLease.Finish(InferenceLeaseState.ResponseAccepted, DateTimeOffset.UtcNow);
            var secondAccepted = ActivityEvent.Create(project.Id, "OllamaResponseAccepted", DateTimeOffset.UtcNow,
                new ActivityDetails(ActivityActor.SoftwareEngineer, ReferenceType: "OllamaRequest", ReferenceId: secondLease.Id,
                    SourceSha256: second.SourceSha256, Model: secondLease.Model));
            Assert.True(await leases.FinishCoordinatedAsync(secondLease, secondAccepted, second, pins, Token));
            var secondInvocation = new CoordinationSourceInvocation(second, authority);
            secondInvocation.Accept(new AcceptedAgentReply("second fixture response", secondLease.Id, pins[0].Digest, secondResponse));
            await authority.CommitTaskAsync(secondInvocation,
                new EngineeringResult(new EngineeringChangeSet("Adds the browser storage helper.",
                    [new EngineeringFileChange("app.js", "Browser storage helper", "const storage = [];")], []), secondResponse),
                null, ledger, Token);

            var result = await authority.FinishAsync(second.Job, readback, Token);
            await authority.RequireCommittedAsync(second.Job, result, Token);
            await Assert.ThrowsAsync<DomainException>(() => authority.RequireCommittedAsync(second.Job,
                Sha256Hex.Of("wrong result").Value, Token));
            if (disposition == 2)
            {
                // Simulate a missing retained receipt; do not infer success from the generated run alone.
                await using var tamper = await db.Contexts.CreateDbContextAsync(Token);
                Assert.Equal(1, await tamper.ActivityEvents.Where(e => e.ProjectId == project.Id &&
                    e.Kind == "CoordinationSourceTaskCommitted" && e.ReferenceSequence == 1).ExecuteDeleteAsync(Token));
                await Assert.ThrowsAsync<DomainException>(() => authority.RequireCommittedAsync(second.Job, result, Token));
            }

            var reviewStore = new EfLeadReviewStore(db.Contexts);
            var leadAdmission = new CoordinationLeadAdmissionService(reviewStore, authority, TimeProvider.System);
            var proposalStore = new EfRepairProposalStore(db.Contexts);
            var preparation = new CoordinationRepairPreparationService(proposalStore, authority, TimeProvider.System);
            Task<CoordinationRepairReservation> PrepareNextAsync() => preparation.ReserveNextAsync(project.Id, grant.Id,
                grant.Revision, grant.BindingSha256, Token);

            async Task<CoordinationWakeResult> WakeAsync(Job completedJob)
            {
                var request = new JobContext(completedJob.Id, completedJob.Kind, completedJob.ProjectId,
                    completedJob.Attempt, completedJob.PayloadJson, completedJob.BindingSha256);
                var identity = await lifecycle.IdentifyWakeAsync(request, Token)
                    ?? throw new InvalidOperationException("Missing durable wake identity");
                return await lifecycle.AdvanceSourceAsync(identity, pins, Token);
            }
            // A committed source receipt is not enough: the durable source job must succeed.
            await Assert.ThrowsAsync<DomainException>(() => leadAdmission.ReserveAsync(project.Id, grant.Id,
                grant.Revision, grant.BindingSha256, Token));

            persisted.Succeed(DateTimeOffset.UtcNow);
            await jobStore.SaveAsync(persisted, null, Token);
            await using var terminal = await db.Contexts.CreateDbContextAsync(Token);
            var terminalGrant = await terminal.CoordinationGrants.SingleAsync(g => g.Id == grant.Id, Token);
            var terminalIntent = await terminal.CoordinationIntents.SingleAsync(i => i.GrantId == grant.Id, Token);
            Assert.Equal(CoordinationIntentState.Succeeded, terminalIntent.State);
            Assert.Equal(result, terminalIntent.ResultSha256);
            Assert.Equal(disposition != 2 ? CoordinationGrantState.Approved : CoordinationGrantState.Interrupted,
                terminalGrant.State);
            Assert.Equal(EngineeringRunStatus.Generated, (await terminal.EngineeringRuns.SingleAsync(
                r => r.Id == first.State.Run.Id, Token)).Status);
            Assert.Equal(2, await terminal.EngineeringSourceWrites.CountAsync(w => w.RunId == first.State.Run.Id, Token));
            Assert.Equal(2, await terminal.EngineeringSourceProvenance.CountAsync(p => p.RunId == first.State.Run.Id, Token));
            Assert.Equal(1, await terminal.Jobs.CountAsync(j => j.ProjectId == project.Id, Token));

            if (disposition == 2)
            {
                await Assert.ThrowsAsync<DomainException>(() => leadAdmission.ReserveAsync(project.Id, grant.Id,
                    grant.Revision, grant.BindingSha256, Token));
                Assert.Empty(await terminal.LeadReviews.Where(r => r.ProjectId == project.Id).ToListAsync(Token));
                return;
            }

            var current = await store.LoadAsync(project.Id, first.State.Run.Id, Token);
            var sourceSha = current.SourceFingerprint();
            await Assert.ThrowsAsync<DomainException>(() => reviewStore.AdmitAsync(project.Id,
                new StartLeadReviewRequest(current.Run.Id, sourceSha), pins[1].Name, pins[1].Digest,
                DateTimeOffset.UtcNow, Token));
            models.Digests[defaults.Qa] = changed[2].Digest;
            await Assert.ThrowsAsync<DomainException>(() => leadAdmission.ReserveAsync(project.Id, grant.Id,
                grant.Revision, grant.BindingSha256, Token));
            models.Digests[defaults.Qa] = pins[2].Digest;

            await Assert.ThrowsAsync<DomainException>(() => leadAdmission.ReserveQaAsync(project.Id, grant.Id,
                grant.Revision, grant.BindingSha256, Token));
            await Assert.ThrowsAsync<DomainException>(PrepareNextAsync);
            var leadWake = await WakeAsync(persisted);
            Assert.True(leadWake.Created);
            var lead = await leadAdmission.ReserveAsync(project.Id, grant.Id, grant.Revision, grant.BindingSha256, Token);
            Assert.False(lead.Created);
            Assert.Equal(leadWake.JobId, lead.JobId);
            Assert.False((await WakeAsync(persisted)).Created);
            var duplicateLead = await leadAdmission.ReserveAsync(project.Id, grant.Id, grant.Revision, grant.BindingSha256, Token);
            Assert.False(duplicateLead.Created);
            Assert.Equal(lead.JobId, duplicateLead.JobId);
            Assert.Equal(lead.BindingSha256, duplicateLead.BindingSha256);
            var leadJob = await jobStore.FindAsync(lead.JobId, Token) ?? throw new InvalidOperationException("Missing review job");
            var leadContext = new JobContext(leadJob.Id, leadJob.Kind, leadJob.ProjectId, leadJob.Attempt,
                leadJob.PayloadJson, leadJob.BindingSha256);
            var leadBinding = await leadAdmission.RequireAsync(leadContext, true, Token);
            Assert.Equal(current.Run.Id, leadBinding.RunId);
            Assert.Equal(sourceSha, leadBinding.SourceSha256);
            Assert.Equal(pins[1].Digest, leadBinding.ModelDigest);
            Assert.Equal(result, leadBinding.CoordinationOrigin!.SourceResultSha256);
            Assert.Equal(first.JobId.Value, leadBinding.CoordinationOrigin.SourceJobId);
            await Assert.ThrowsAsync<DomainException>(() => leadAdmission.RequireAsync(leadContext with
            {
                BindingSha256 = Sha256Hex.Of("other review binding").Value,
            }, true, Token));
            await Assert.ThrowsAsync<DomainException>(() => leadAdmission.RequireAsync(leadContext, false, Token));
            var ordinaryLead = InferenceLease.Start(project.Id, AgentRole.LeadSoftwareEngineer,
                SourceReviewRoles.ReferenceFor(lead.JobId, "index.html"), sourceSha, pins[1].Name, DateTimeOffset.UtcNow);
            await Assert.ThrowsAsync<DomainException>(() => leases.StartAsync(ordinaryLead,
                ActivityEvent.Create(project.Id, "OllamaRequestStarted", DateTimeOffset.UtcNow,
                    new ActivityDetails(ActivityActor.LeadSoftwareEngineer, ReferenceType: "OllamaRequest",
                        ReferenceId: ordinaryLead.Id, SourceSha256: sourceSha, Model: pins[1].Name)), Token));

            leadJob.Admit(DateTimeOffset.UtcNow);
            await jobStore.SaveAsync(leadJob, null, Token);
            leadJob.Start(DateTimeOffset.UtcNow);
            await jobStore.SaveAsync(leadJob, null, Token);
            Assert.Equal(leadBinding, await leadAdmission.RequireAsync(leadContext with { Attempt = 1 }, false, Token));
            await Assert.ThrowsAsync<DomainException>(() => reviewStore.RequireWorkAsync(project.Id, lead.JobId,
                lead.BindingSha256, Token));
            if (disposition >= 3)
            {
                leadContext = leadContext with { Attempt = 1 };
                if (disposition == 15)
                {
                    await AssertRejectionRecordedAsync(new LeadReviewHandler(Runner(), new RejectingReviewer(), reviewStore, null!,
                        NullLogger<LeadReviewHandler>.Instance, null!, leadAdmission), leadContext, "LeadReviewOutputRejected");
                    return;
                }

                var work = await leadAdmission.RequireWorkAsync(leadContext, Token);
                var candidates = new List<CoordinatedLeadCandidate>();
                foreach (var file in work.Source.Sources.OrderBy(f => f.Path, StringComparer.Ordinal))
                {
                    var fileRound = new CoordinationLeadRound(leadContext, leadBinding, file.Path, file.Sha256);
                    var fileInvocation = new CoordinationLeadInvocation(fileRound, file, leadAdmission);
                    var answer = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        disposition = disposition is 8 or 10 ? "ChangesRequested" : "Approved",
                        summary = "Independent assessment of the assigned source file.",
                        findings = disposition is 8 or 10 ? new object[]
                        {
                            new
                            {
                                severity = "Major", category = "Correctness", path = file.Path, line = 1,
                                evidence = file.Content.Split('\n')[0], impact = "Fixture reports a material source concern.",
                                resolution = "Review and resolve the reported source concern.",
                                verification = "Independently test the approved behavior.",
                            },
                        } : Array.Empty<object>(),
                    });
                    var replyHash = Sha256Hex.Of(answer).Value;
                    var reviewResult = new LeadReviewResult(LeadReviewContract.Parse(answer, file), replyHash);
                    Assert.Throws<DomainException>(() => fileInvocation.RequireAccepted(reviewResult));
                    var fileLease = InferenceLease.Start(project.Id, AgentRole.LeadSoftwareEngineer, fileRound.ReferenceId,
                        leadBinding.SourceSha256, leadBinding.Model, DateTimeOffset.UtcNow);
                    ActivityEvent LeadEvent(string kind, string payload) =>
                        ActivityEvent.Create(project.Id, kind, DateTimeOffset.UtcNow,
                            new ActivityDetails(ActivityActor.LeadSoftwareEngineer, ReferenceType: "OllamaRequest",
                                ReferenceId: fileLease.Id, SourceSha256: fileLease.SourceSha256, Model: fileLease.Model,
                                PayloadJson: payload));
                    var start = LeadEvent("OllamaRequestStarted", fileRound.AdmissionPayload());
                    await Assert.ThrowsAsync<DomainException>(() => leases.StartCoordinatedLeadAsync(fileLease, start,
                        fileRound with { FileSha256 = Sha256Hex.Of("foreign file").Value }, pins, Token));
                    await Assert.ThrowsAsync<DomainException>(() => leases.StartCoordinatedLeadAsync(fileLease, start,
                        fileRound, changed, Token));
                    await leases.StartCoordinatedLeadAsync(fileLease, start, fileRound, pins, Token);
                    fileLease.Observe(new ResponseObservation(pins[1].Digest, pins[1].Digest, replyHash));
                    fileLease.Finish(InferenceLeaseState.ResponseAccepted, DateTimeOffset.UtcNow);
                    var completion = LeadEvent("OllamaResponseAccepted", fileRound.CompletionPayload(replyHash));
                    await Assert.ThrowsAsync<DomainException>(() => leases.FinishAsync(fileLease, completion, Token));
                    await Assert.ThrowsAsync<DomainException>(() => leases.FinishCoordinatedLeadAsync(fileLease,
                        completion, fileRound, changed, Token));
                    Assert.True(await leases.FinishCoordinatedLeadAsync(fileLease, completion, fileRound, pins, Token));
                    await fileInvocation.AcceptAsync(new AcceptedAgentReply(answer, fileLease.Id, pins[1].Digest, replyHash), Token);
                    Assert.Throws<DomainException>(() => fileInvocation.RequireAccepted(reviewResult with
                    {
                        Assessment = reviewResult.Assessment with { Summary = "Different, otherwise valid assessment." },
                    }));
                    candidates.Add(new(reviewResult, fileInvocation.RequireAccepted(reviewResult)));
                }

                await Assert.ThrowsAsync<DomainException>(() => leadAdmission.CompleteAsync(leadContext,
                    [candidates[0]], Token));
                var substituted = candidates.ToArray();
                substituted[0] = substituted[0] with
                {
                    Evidence = substituted[0].Evidence with { LeaseId = substituted[1].Evidence.LeaseId },
                };
                await Assert.ThrowsAsync<DomainException>(() => leadAdmission.CompleteAsync(leadContext, substituted, Token));
                models.Digests[defaults.Qa] = changed[2].Digest;
                await Assert.ThrowsAsync<DomainException>(() => leadAdmission.CompleteAsync(leadContext, candidates, Token));
                models.Digests[defaults.Qa] = pins[2].Digest;
                var reviewReceipt = await leadAdmission.CompleteAsync(leadContext, candidates, Token);
                await leadAdmission.RequireCommittedAsync(leadContext, reviewReceipt, Token);
                await Assert.ThrowsAsync<DomainException>(() => leadAdmission.CompleteAsync(leadContext, candidates, Token));
                await Assert.ThrowsAsync<DomainException>(() => leadAdmission.RequireCommittedAsync(leadContext,
                    Sha256Hex.Of("wrong review receipt").Value, Token));

                if (disposition == 4)
                {
                    await using var tamper = await db.Contexts.CreateDbContextAsync(Token);
                    var missing = candidates[0].Evidence.LeaseId;
                    Assert.Equal(1, await tamper.ActivityEvents.Where(e => e.ProjectId == project.Id &&
                        e.Kind == "OllamaResponseAccepted" && e.ReferenceId == missing).ExecuteDeleteAsync(Token));
                    await Assert.ThrowsAsync<DomainException>(() => leadAdmission.RequireCommittedAsync(leadContext, reviewReceipt, Token));
                }

                // A saved Lead assessment is not sufficient until the durable job succeeds.
                await Assert.ThrowsAsync<DomainException>(() => leadAdmission.ReserveQaAsync(project.Id, grant.Id,
                    grant.Revision, grant.BindingSha256, Token));
                leadJob.Succeed(DateTimeOffset.UtcNow);
                await jobStore.SaveAsync(leadJob, null, Token);
                await using var completed = await db.Contexts.CreateDbContextAsync(Token);
                var savedReview = await completed.LeadReviews.SingleAsync(r => r.Id == lead.JobId, Token);
                Assert.Equal(LeadReviewState.Reviewed, savedReview.State);
                Assert.Equal(2, savedReview.Reports().Count);
                var savedIntent = await completed.CoordinationIntents.SingleAsync(i => i.GrantId == grant.Id &&
                    i.Operation == CoordinationOperation.LeadReview, Token);
                Assert.Equal(CoordinationIntentState.Succeeded, savedIntent.State);
                Assert.Equal(reviewReceipt, savedIntent.ResultSha256);
                Assert.Equal(disposition != 4 ? CoordinationGrantState.Approved : CoordinationGrantState.Interrupted,
                    (await completed.CoordinationGrants.SingleAsync(g => g.Id == grant.Id, Token)).State);
                var view = await reviewStore.GetAsync(project.Id, lead.JobId, Token);
                Assert.Equal(disposition != 4, view.Current);
                Assert.False(view.Verified);
                Assert.False(view.ExecutionEnabled);
                Assert.Equal(2, await completed.Jobs.CountAsync(j => j.ProjectId == project.Id, Token));
                Assert.Equal(2, await completed.EngineeringSourceWrites.CountAsync(w => w.RunId == current.Run.Id, Token));

                if (disposition == 4)
                {
                    await Assert.ThrowsAsync<DomainException>(() => leadAdmission.ReserveQaAsync(project.Id, grant.Id,
                        grant.Revision, grant.BindingSha256, Token));
                    return;
                }

                if (disposition < 5)
                {
                    return;
                }

                models.Digests[defaults.Qa] = changed[2].Digest;
                await Assert.ThrowsAsync<DomainException>(() => leadAdmission.ReserveQaAsync(project.Id, grant.Id,
                    grant.Revision, grant.BindingSha256, Token));
                models.Digests[defaults.Qa] = pins[2].Digest;
                await Assert.ThrowsAsync<DomainException>(() => reviewStore.AdmitAsync(project.Id,
                    new StartLeadReviewRequest(current.Run.Id, sourceSha), pins[2].Name, pins[2].Digest,
                    DateTimeOffset.UtcNow, Token, AgentRole.QaEngineer));
                await Assert.ThrowsAsync<DomainException>(PrepareNextAsync);
                var qaWake = await WakeAsync(leadJob);
                Assert.True(qaWake.Created);
                var qa = await leadAdmission.ReserveQaAsync(project.Id, grant.Id, grant.Revision, grant.BindingSha256, Token);
                Assert.False(qa.Created);
                Assert.Equal(qaWake.JobId, qa.JobId);
                Assert.False((await WakeAsync(leadJob)).Created);
                var duplicateQa = await leadAdmission.ReserveQaAsync(project.Id, grant.Id, grant.Revision, grant.BindingSha256, Token);
                Assert.False(duplicateQa.Created);
                Assert.Equal(qa.JobId, duplicateQa.JobId);
                var qaJob = await jobStore.FindAsync(qa.JobId, Token) ?? throw new InvalidOperationException("Missing QA job");
                var qaContext = new JobContext(qaJob.Id, qaJob.Kind, qaJob.ProjectId, qaJob.Attempt,
                    qaJob.PayloadJson, qaJob.BindingSha256);
                var qaBinding = await leadAdmission.RequireAsync(qaContext, true, Token);
                Assert.Equal(sourceSha, qaBinding.SourceSha256);
                Assert.Equal(leadBinding.LineageSha256, qaBinding.LineageSha256);
                Assert.Equal(leadBinding.PlanSha256, qaBinding.PlanSha256);
                Assert.Equal(pins[2].Digest, qaBinding.ModelDigest);
                Assert.Equal(lead.JobId.Value, qaBinding.CoordinationOrigin!.LeadJobId);
                Assert.Equal(savedIntent.Id, qaBinding.CoordinationOrigin.LeadIntentId);
                Assert.Equal(reviewReceipt, qaBinding.CoordinationOrigin.LeadResultSha256);
                Assert.Equal(result, qaBinding.CoordinationOrigin.SourceResultSha256);
                Assert.Equal(qa.BindingSha256, qaBinding.Digest(AgentRole.QaEngineer));
                Assert.NotEqual(qaBinding.Digest(), qa.BindingSha256);
                qaJob.Admit(DateTimeOffset.UtcNow);
                await jobStore.SaveAsync(qaJob, null, Token);
                qaJob.Start(DateTimeOffset.UtcNow);
                await jobStore.SaveAsync(qaJob, null, Token);
                qaContext = qaContext with { Attempt = 1 };

                if (disposition == 16)
                {
                    await AssertRejectionRecordedAsync(new QaReviewHandler(Runner(), new RejectingReviewer(), reviewStore, null!,
                        leadAdmission), qaContext, "QaReviewOutputRejected");
                    await using var saved = await db.Contexts.CreateDbContextAsync(Token);
                    var leftOut = Assert.Single(await saved.ActivityEvents.Where(e => e.ProjectId == project.Id &&
                        e.Kind == "QaReviewEvidenceLeftOut").ToListAsync(Token));
                    Assert.EndsWith(""","leftOut":3}""", leftOut.PayloadJson, StringComparison.Ordinal);
                    return;
                }

                if (disposition == 7)
                {
                    // Loss of predecessor receipt after QA reservation fences the running job.
                    await using var tamperLead = await db.Contexts.CreateDbContextAsync(Token);
                    Assert.Equal(1, await tamperLead.ActivityEvents.Where(e => e.ProjectId == project.Id &&
                        e.Kind == "CoordinationLeadReviewCompleted" && e.ReferenceId == savedIntent.Id).ExecuteDeleteAsync(Token));
                    await Assert.ThrowsAsync<DomainException>(() => leadAdmission.RequireWorkAsync(qaContext, Token));
                    qaJob.Fail(ErrorCode.DelegationNotAuthorized, false, DateTimeOffset.UtcNow);
                    await jobStore.SaveAsync(qaJob, null, Token);
                    await using var failedQa = await db.Contexts.CreateDbContextAsync(Token);
                    Assert.Equal(CoordinationGrantState.Interrupted, (await failedQa.CoordinationGrants.SingleAsync(
                        g => g.Id == grant.Id, Token)).State);
                    Assert.Equal(LeadReviewState.Failed, (await failedQa.LeadReviews.SingleAsync(r => r.Id == qa.JobId, Token)).State);
                    Assert.Equal(3, await failedQa.Jobs.CountAsync(j => j.ProjectId == project.Id, Token));
                    return;
                }

                var qaWork = await leadAdmission.RequireWorkAsync(qaContext, Token);
                var qaCandidates = new List<CoordinatedQaCandidate>();
                foreach (var file in qaWork.Source.Sources.OrderBy(f => f.Path, StringComparer.Ordinal))
                {
                    var roundQa = new CoordinationLeadRound(qaContext, qaBinding, file.Path, file.Sha256);
                    var snapshot = new LeadReviewRequest(project.Id, qaBinding.Model, roundQa.ReferenceId, qaWork.Objective,
                        qaWork.Source.Planning.Specification!.Content, qaWork.Source.Planning.RequireCurrentApprovedPlan(),
                        qaWork.Source.Planning.Architecture, sourceSha, file, qaWork.Source.Sources,
                        (_, _) => Task.CompletedTask);
                    var qaInvocation = new CoordinationLeadInvocation(roundQa, file, leadAdmission, snapshot.ReviewedSource());
                    var answer = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        summary = "Static assessment requires independent functional verification.",
                        findings = disposition >= 8 ? new object[]
                        {
                            new
                            {
                                severity = "Major", requirement = "Preserve the approved behavior.",
                                evidence = "Fixture reports a grounded static concern.",
                                recommendation = "Review the source and verify the approved behavior.",
                                criterionId = (string?)null, sourceExcerpt = file.Content.Split('\n')[0],
                            },
                        } : Array.Empty<object>(),
                        manualChecks = new[] { "Verify the approved behavior in an independently authorized test." },
                        implementationEvidence = Array.Empty<object>(),
                        crossFileObservations = Array.Empty<object>(),
                    });
                    var hash = Sha256Hex.Of(answer).Value;
                    var assessment = QaReviewContract.Parse(answer, snapshot.Plan, file,
                        QaReviewContract.Companions(snapshot.Architecture, file, snapshot.Files));
                    var qaResult = new QaReviewResult(assessment, hash);
                    var qaLease = InferenceLease.Start(project.Id, AgentRole.QaEngineer, roundQa.ReferenceId,
                        sourceSha, qaBinding.Model, DateTimeOffset.UtcNow);
                    ActivityEvent QaEvent(string kind, string payload) =>
                        ActivityEvent.Create(project.Id, kind, DateTimeOffset.UtcNow,
                            new ActivityDetails(ActivityActor.QaEngineer, ReferenceType: "OllamaRequest",
                                ReferenceId: qaLease.Id, SourceSha256: sourceSha, Model: qaBinding.Model, PayloadJson: payload));
                    var startQa = QaEvent("OllamaRequestStarted", roundQa.AdmissionPayload());
                    await Assert.ThrowsAsync<DomainException>(() => leases.StartAsync(qaLease, startQa, Token));
                    await Assert.ThrowsAsync<DomainException>(() => leases.StartCoordinatedLeadAsync(qaLease, startQa,
                        roundQa with { Binding = leadBinding }, pins, Token));
                    await leases.StartCoordinatedLeadAsync(qaLease, startQa, roundQa, pins, Token);
                    qaLease.Observe(new ResponseObservation(pins[2].Digest, pins[2].Digest, hash));
                    qaLease.Finish(InferenceLeaseState.ResponseAccepted, DateTimeOffset.UtcNow);
                    var acceptedQa = QaEvent("OllamaResponseAccepted", roundQa.CompletionPayload(hash));
                    await Assert.ThrowsAsync<DomainException>(() => leases.FinishCoordinatedLeadAsync(qaLease,
                        acceptedQa, roundQa, changed, Token));
                    Assert.True(await leases.FinishCoordinatedLeadAsync(qaLease, acceptedQa, roundQa, pins, Token));
                    await qaInvocation.AcceptAsync(new AcceptedAgentReply(answer, qaLease.Id, pins[2].Digest, hash), Token);
                    Assert.Throws<DomainException>(() => qaInvocation.RequireAccepted(qaResult with
                    {
                        Assessment = assessment with { Summary = "Different but syntactically valid assessment." },
                    }));
                    qaCandidates.Add(new(qaResult, qaInvocation.RequireAccepted(qaResult)));
                }

                await Assert.ThrowsAsync<DomainException>(() => leadAdmission.CompleteQaAsync(qaContext, [qaCandidates[0]], Token));
                var crossed = qaCandidates.ToArray();
                crossed[0] = crossed[0] with { Evidence = crossed[0].Evidence with { LeaseId = candidates[0].Evidence.LeaseId } };
                await Assert.ThrowsAsync<DomainException>(() => leadAdmission.CompleteQaAsync(qaContext, crossed, Token));
                var forged = qaCandidates.ToArray();
                var modified = forged[0].Result.Assessment with { Summary = "Substituted assessment despite a valid original lease." };
                forged[0] = forged[0] with
                {
                    Result = forged[0].Result with { Assessment = modified },
                    Evidence = forged[0].Evidence with { AssessmentSha256 = CanonicalJson.Hash(modified).Value },
                };
                await Assert.ThrowsAsync<DomainException>(() => leadAdmission.CompleteQaAsync(qaContext, forged, Token));
                var qaReceipt = await leadAdmission.CompleteQaAsync(qaContext, qaCandidates, Token);
                await leadAdmission.RequireCommittedAsync(qaContext, qaReceipt, Token);
                await Assert.ThrowsAsync<DomainException>(() => leadAdmission.CompleteQaAsync(qaContext, qaCandidates, Token));
                if (disposition == 6)
                {
                    await using var tamperQa = await db.Contexts.CreateDbContextAsync(Token);
                    Assert.Equal(1, await tamperQa.ActivityEvents.Where(e => e.ProjectId == project.Id &&
                        e.Kind == "OllamaResponseAccepted" && e.ReferenceId == qaCandidates[0].Evidence.LeaseId).ExecuteDeleteAsync(Token));
                    await Assert.ThrowsAsync<DomainException>(() => leadAdmission.RequireCommittedAsync(qaContext, qaReceipt, Token));
                }

                await Assert.ThrowsAsync<DomainException>(PrepareNextAsync);
                qaJob.Succeed(DateTimeOffset.UtcNow);
                await jobStore.SaveAsync(qaJob, null, Token);
                await using var finalQa = await db.Contexts.CreateDbContextAsync(Token);
                Assert.Equal(disposition != 6 ? CoordinationGrantState.Approved : CoordinationGrantState.Interrupted,
                    (await finalQa.CoordinationGrants.SingleAsync(g => g.Id == grant.Id, Token)).State);
                var qaIntent = await finalQa.CoordinationIntents.SingleAsync(i => i.GrantId == grant.Id &&
                    i.Operation == CoordinationOperation.QaReview, Token);
                Assert.Equal(CoordinationIntentState.Succeeded, qaIntent.State);
                Assert.Equal(qaReceipt, qaIntent.ResultSha256);
                var qaView = await reviewStore.GetQaAsync(project.Id, qa.JobId, Token);
                Assert.Equal(disposition != 6, qaView.Current);
                Assert.False(qaView.Verified);
                Assert.False(qaView.ExecutionEnabled);
                Assert.Equal("RequiresTesting", qaView.VerificationStatus);
                Assert.Equal(2, qaView.Reports.Count);
                Assert.Equal(3, await finalQa.Jobs.CountAsync(j => j.ProjectId == project.Id, Token));
                Assert.Equal(2, await finalQa.EngineeringSourceWrites.CountAsync(w => w.RunId == current.Run.Id, Token));

                if (disposition == 6)
                {
                    await Assert.ThrowsAsync<DomainException>(PrepareNextAsync);
                    return;
                }

                var expectedProposals = disposition switch { 5 => 0, 9 => 1, _ => 2 };
                var leaseCount = await finalQa.InferenceLeases.CountAsync(l => l.ProjectId == project.Id, Token);
                // No ordinary owner attribution or competing proposal while the grant owns preparation.
                await Assert.ThrowsAsync<DomainException>(() => proposalStore.ProposeAsync(project.Id,
                    new CreateRepairProposalRequest(qa.JobId.Value), DateTimeOffset.UtcNow, Token));
                var completedWakeJob = qaJob;
                for (var index = 0; index < expectedProposals; index++)
                {
                    var reservation = await WakeAsync(completedWakeJob);
                    Assert.Equal("Reserved", reservation.Disposition);
                    Assert.True(reservation.Created);
                    var pending = await WakeAsync(completedWakeJob);
                    Assert.False(pending.Created);
                    Assert.Equal(reservation.JobId, pending.JobId);
                    var proposalJob = await jobStore.FindAsync(reservation.JobId!.Value, Token)
                        ?? throw new InvalidOperationException("Missing proposal job");
                    var proposalContext = new JobContext(proposalJob.Id, proposalJob.Kind, proposalJob.ProjectId,
                        proposalJob.Attempt, proposalJob.PayloadJson, proposalJob.BindingSha256);
                    var input = proposalContext.Payload<CoordinationRepairJob>();
                    Assert.Equal(expectedProposals == 2 && index == 0 ? CoordinationOperation.PrepareLeadRepairProposal :
                        CoordinationOperation.PrepareQaRepairProposal, input.Operation);
                    Assert.Equal(reviewReceipt, input.LeadResultSha256);
                    Assert.Equal(qaReceipt, input.QaResultSha256);
                    await preparation.RequireAsync(proposalContext, true, Token);
                    await Assert.ThrowsAsync<DomainException>(() => preparation.RequireAsync(proposalContext with
                    {
                        BindingSha256 = Sha256Hex.Of("substituted proposal binding").Value,
                    }, true, Token));
                    proposalJob.Admit(DateTimeOffset.UtcNow);
                    await jobStore.SaveAsync(proposalJob, null, Token);
                    proposalJob.Start(DateTimeOffset.UtcNow);
                    await jobStore.SaveAsync(proposalJob, null, Token);
                    proposalContext = proposalContext with { Attempt = 1 };
                    models.Digests[defaults.Qa] = changed[2].Digest;
                    await Assert.ThrowsAsync<DomainException>(() => preparation.CommitAsync(proposalContext, Token));
                    models.Digests[defaults.Qa] = pins[2].Digest;
                    var proposalReceipt = await preparation.CommitAsync(proposalContext, Token);
                    await preparation.RequireCommittedAsync(proposalContext, proposalReceipt, Token);
                    await Assert.ThrowsAsync<DomainException>(() => preparation.CommitAsync(proposalContext, Token));
                    Assert.False((await PrepareNextAsync()).Created);
                    if (disposition == 10)
                    {
                        await using var tamperProposal = await db.Contexts.CreateDbContextAsync(Token);
                        Assert.Equal(1, await tamperProposal.ActivityEvents.Where(e => e.ProjectId == project.Id &&
                            e.Kind == "CoordinationRepairProposalPrepared").ExecuteDeleteAsync(Token));
                        await Assert.ThrowsAsync<DomainException>(() => preparation.RequireCommittedAsync(
                            proposalContext, proposalReceipt, Token));
                    }

                    proposalJob.Succeed(DateTimeOffset.UtcNow);
                    await jobStore.SaveAsync(proposalJob, null, Token);
                    completedWakeJob = proposalJob;
                    if (disposition == 10)
                    {
                        await Assert.ThrowsAsync<DomainException>(PrepareNextAsync);
                        await using var uncertain = await db.Contexts.CreateDbContextAsync(Token);
                        Assert.Equal(CoordinationGrantState.Interrupted, (await uncertain.CoordinationGrants.SingleAsync(
                            g => g.Id == grant.Id, Token)).State);
                        Assert.Equal(1, await uncertain.RepairProposals.CountAsync(p => p.ProjectId == project.Id, Token));
                        Assert.Equal(4, await uncertain.Jobs.CountAsync(j => j.ProjectId == project.Id, Token));
                        return;
                    }
                }

                var close = await WakeAsync(completedWakeJob);
                Assert.False(close.Created);
                Assert.Null(close.JobId);
                Assert.Equal(expectedProposals == 0 ? "StaticReviewCompleteRequiresTesting" : "NeedsOwnerRepairAuthority",
                    close.Disposition);
                await Assert.ThrowsAsync<DomainException>(PrepareNextAsync);
                Assert.Equal("NoApprovedGrant", (await WakeAsync(completedWakeJob)).Disposition);
                var reconciliation = await lifecycle.ReconcileAsync(project.Id, CoordinationPhase.SourceAndReview, grant.Id, Token);
                Assert.Equal(3 + expectedProposals, reconciliation.Entries.Count);
                Assert.All(reconciliation.Entries, entry =>
                {
                    Assert.True(entry.DurableSuccessPair);
                    Assert.True(entry.ReceiptPresent);
                });
                Assert.False(reconciliation.MayReplay);
                await using var prepared = await db.Contexts.CreateDbContextAsync(Token);
                Assert.Equal(CoordinationGrantState.Completed, (await prepared.CoordinationGrants.SingleAsync(
                    g => g.Id == grant.Id, Token)).State);
                var proposals = await prepared.RepairProposals.Where(p => p.ProjectId == project.Id).ToListAsync(Token);
                Assert.Equal(expectedProposals, proposals.Count);
                Assert.Equal(expectedProposals, proposals.Select(p => p.ReviewId).Distinct().Count());
                foreach (var proposal in proposals)
                {
                    var proposalView = await proposalStore.GetAsync(project.Id, proposal.Id, Token);
                    Assert.True(proposalView.Current);
                    Assert.Equal("NeedsTriage", proposalView.State);
                    Assert.Empty(proposalView.Decisions);
                    Assert.Empty(proposalView.CandidatePaths);
                    Assert.False(proposalView.SourceWriteAuthorized);
                    Assert.False(proposalView.ExecutionEnabled);
                    Assert.Equal(2, proposalView.Snapshot.Findings.Count);
                }

                Assert.Equal(3 + expectedProposals, await prepared.Jobs.CountAsync(j => j.ProjectId == project.Id, Token));
                Assert.Equal(leaseCount, await prepared.InferenceLeases.CountAsync(l => l.ProjectId == project.Id, Token));
                Assert.Equal(2, await prepared.EngineeringSourceWrites.CountAsync(w => w.RunId == current.Run.Id, Token));
                Assert.Empty(await prepared.ActivityEvents.Where(e => e.ProjectId == project.Id &&
                    e.Kind == "RepairRequested").ToListAsync(Token));
                return;
            }

            leadJob.Fail(ErrorCode.DelegationNotAuthorized, false, DateTimeOffset.UtcNow);
            await jobStore.SaveAsync(leadJob, null, Token);
            await using var final = await db.Contexts.CreateDbContextAsync(Token);
            Assert.Equal(CoordinationGrantState.Interrupted, (await final.CoordinationGrants.SingleAsync(
                g => g.Id == grant.Id, Token)).State);
            Assert.Equal(CoordinationIntentState.Interrupted, (await final.CoordinationIntents.SingleAsync(
                i => i.GrantId == grant.Id && i.Operation == CoordinationOperation.LeadReview, Token)).State);
            Assert.Equal(LeadReviewState.Failed, (await final.LeadReviews.SingleAsync(r => r.Id == lead.JobId, Token)).State);
            Assert.Equal(2, await final.Jobs.CountAsync(j => j.ProjectId == project.Id, Token));
            Assert.Equal(2, await final.EngineeringSourceWrites.CountAsync(w => w.RunId == current.Run.Id, Token));
            return;
        }

        var jobs = db.Get<IJobStore>();
        var failed = await jobs.FindAsync(first.JobId, Token) ?? throw new InvalidOperationException("Missing job");
        failed.Fail(ErrorCode.DelegationNotAuthorized, false, DateTimeOffset.UtcNow);
        await jobs.SaveAsync(failed, null, Token);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            var savedGrant = await context.CoordinationGrants.SingleAsync(g => g.Id == grant.Id, Token);
            var intent = await context.CoordinationIntents.SingleAsync(i => i.GrantId == grant.Id, Token);
            Assert.Equal(CoordinationGrantState.Interrupted, savedGrant.State);
            Assert.Equal(CoordinationStopReason.FailedPredecessor, savedGrant.StopReason);
            Assert.Equal(CoordinationIntentState.Interrupted, intent.State);
            Assert.Equal(EngineeringRunStatus.Failed, (await context.EngineeringRuns.SingleAsync(
                r => r.Id == first.State.Run.Id, Token)).Status);
            Assert.Equal(1, await context.Jobs.CountAsync(j => j.ProjectId == project.Id, Token));
        }

        var retained = await ReserveAsync();
        Assert.False(retained.Created);
        Assert.Equal(first.JobId, retained.JobId);
        Assert.Equal(EngineeringRunStatus.Failed, retained.State.Run.Status);

        await Assert.ThrowsAsync<DomainException>(() =>
            leases.StartCoordinatedAsync(competing, Started(competing, round.AdmissionPayload()), round, pins, Token));

        ActivityEvent Started(InferenceLease request, string payload) =>
            ActivityEvent.Create(project.Id, "OllamaRequestStarted", now,
                new ActivityDetails(ActivityActor.SoftwareEngineer, ReferenceType: "OllamaRequest", ReferenceId: request.Id,
                    SourceSha256: request.SourceSha256, Model: request.Model, PayloadJson: payload));

        SourceReviewJobRunner Runner() => new(new EfLeadReviewStore(db.Contexts), models, new NoNotifier(), TimeProvider.System, roleModels);

        async Task AssertRejectionRecordedAsync(IJobHandler handler, JobContext job, string kind)
        {
            var outcome = await handler.RunAsync(job, Token);
            Assert.Equal(ErrorCode.ModelOutputRejected, outcome.Error);
            await using var context = await db.Contexts.CreateDbContextAsync(Token);
            var saved = Assert.Single(await context.ActivityEvents.Where(e => e.ProjectId == project.Id && e.Kind == kind).ToListAsync(Token));
            Assert.Equal(job.Id.Value, saved.ReferenceId);
            Assert.EndsWith(""","attempt":2,"category":"FIXTURE_REASON"}""", saved.PayloadJson, StringComparison.Ordinal);
            Assert.Equal(LeadReviewState.Failed, (await context.LeadReviews.SingleAsync(r => r.Id == job.Id, Token)).State);
        }

        Task<EfEngineeringStore.CoordinatedSourceReservation> ReserveAsync() =>
            store.ReserveCoordinatedSourceAsync(project.Id, grant.Id, 1, grant.BindingSha256,
                plan.Revision, plan.PlanSha256, preview.Confirmation, pins, now, Token);
    }

    private sealed class RejectingReviewer : ILeadSourceReviewer, IQaSourceReviewer
    {
        public async Task<LeadReviewResult> ReviewAsync(LeadReviewRequest request, CancellationToken cancellation)
        {
            await request.OnRejected(2, "FIXTURE_REASON");
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        public async Task<QaReviewResult> ReviewAsync(QaReviewRequest request, CancellationToken cancellation)
        {
            await request.Snapshot.OnEvidenceLeftOut!(3);
            await request.Snapshot.OnRejected(2, "FIXTURE_REASON");
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }
    }

    private sealed class NoNotifier : IActivityNotifier
    {
        public Task NotifyAsync(ProjectId projectId, CancellationToken cancellation) => Task.CompletedTask;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class NoGraphLedger : IAtlasLedger
    {
        public AtlasLedgerEntry? Next(string runId, int sequence, string workItemId,
            IReadOnlyList<EngineeringSourceFile> before, IReadOnlyList<EngineeringSourceFile> after, DateTimeOffset now) => null;
    }

    private sealed class LocalCatalog(ModelDefaults defaults) : IModelCatalog
    {
        public Dictionary<string, string?> Digests { get; } = new(StringComparer.Ordinal)
        {
            [defaults.Coder] = Sha256Hex.Of(defaults.Coder).Value,
            [defaults.Reviewer] = Sha256Hex.Of(defaults.Reviewer).Value,
            [defaults.Qa] = Sha256Hex.Of(defaults.Qa).Value,
        };

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<string>>([.. Digests.Keys]);

        public Task<string?> DigestAsync(string model, CancellationToken cancellation) =>
            Task.FromResult(Digests.GetValueOrDefault(model));
    }

    private sealed class UnusedInheritance : IInheritedModelSource
    {
        public Task<(string? Interview, string? Inherited)> GetAsync(ProjectId projectId, CancellationToken cancellation) =>
            throw new InvalidOperationException("Fixed owner-local roster must not use inherited choices.");
    }
}
