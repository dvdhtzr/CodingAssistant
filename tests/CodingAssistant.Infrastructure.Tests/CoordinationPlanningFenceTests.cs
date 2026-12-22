using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.CoordinationWorkflows;
using CodingAssistant.Application.Discovery;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class CoordinationPlanningFenceTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Exact_accepted_lease_and_new_artifact_are_required_and_committed_together()
    {
        var now = DateTimeOffset.UtcNow;
        var project = Project.Create(HexId.New(), "Journal", "Keep a journal offline", now);
        var interview = new Interview(project.Id, null, [], []);
        interview.CommitTurn(0, null, PlanningScenario.Model, new InterviewReply("Who uses this application?", false), now);
        interview.CommitTurn(1, "Personal use", PlanningScenario.Model, new InterviewReply("Requirements ready for review.", true), now);
        var modelDigest = Sha256Hex.Of("fixture").Value;
        var grant = CoordinationGrant.Propose(new(1, project.Id.Value, HexId.New(), 1, CoordinationPhase.Planning,
            CoordinationPlanning.CaptureBaseline(project, interview, new PlanningState(project.Id, null, [], []), null),
            [.. CoordinationOperations.For(CoordinationPhase.Planning)],
            [.. CoordinationOperations.ModelRoles(CoordinationPhase.Planning).Select(role =>
                new CoordinationModel(role, PlanningScenario.Model, modelDigest))],
            CoordinationGrantBinding.OrdinaryContext, now, now.AddHours(1)));
        grant.Approve(1, grant.BindingSha256, "APPROVE COORDINATION " + grant.BindingSha256, now);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.Projects.Add(project);
            context.AddRange(interview.Added);
            context.CoordinationGrants.Add(grant);
            await context.SaveChangesAsync(Token);
        }

        JobContext running;
        CoordinationPlanningInput input;
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Token);
            var reservation = await EfCoordinationPlanningFence.ReserveAsync(context, project.Id, grant.Id,
                grant.Revision, grant.BindingSha256, now, Token);
            await context.SaveChangesAsync(Token);
            var job = await context.Jobs.SingleAsync(j => j.Id == reservation!.Id, Token);
            input = new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256)
                .Payload<CoordinationPlanningJob>().Input;
            job.Admit(now);
            job.Start(now);
            running = new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256);
            await context.SaveChangesAsync(Token);
            await transaction.CommitAsync(Token);
        }

        var invocation = new CoordinationPlanningInvocation(running, input, _ => Task.CompletedTask);
        var content = "# Journal\n" + new string('s', 200);
        (Specification Result, IReadOnlyList<ActivityEvent> Activity) Save(Interview saved) =>
            (saved.CommitDraft(input.InterviewSequence, input.Model, content, DateTimeOffset.UtcNow), []);
        var store = db.Get<IInterviewStore>();
        await Assert.ThrowsAsync<DomainException>(() => store.UpdateCoordinatedAsync(project.Id, invocation, Save, Token));
        var lease = InferenceLease.Start(project.Id, AgentRole.ProductOwner, invocation.ReferenceId, input.Digest(), input.Model, now);
        var responseHash = Sha256Hex.Of(content).Value;
        lease.Observe(new ResponseObservation(modelDigest, modelDigest, responseHash));
        lease.Finish(InferenceLeaseState.ResponseAccepted, now);
        invocation.Accept(new(content, lease.Id, modelDigest, responseHash));

        // A request-local receipt is not sufficient without its durable lease.
        await Assert.ThrowsAsync<DomainException>(() => store.UpdateCoordinatedAsync(project.Id, invocation, Save, Token));
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.InferenceLeases.Add(lease);
            await context.SaveChangesAsync(Token);
        }

        var result = await store.UpdateCoordinatedAsync(project.Id, invocation, Save, Token);
        await Assert.ThrowsAsync<DomainException>(() => store.UpdateCoordinatedAsync(project.Id, invocation, Save, Token));
        await using var read = await db.Contexts.CreateDbContextAsync(Token);
        var savedGrant = await read.CoordinationGrants.SingleAsync(g => g.ProjectId == project.Id, Token);
        var intent = await read.CoordinationIntents.SingleAsync(i => i.ProjectId == project.Id, Token);
        Assert.Equal(CoordinationIntentState.Succeeded, intent.State);
        Assert.Equal(result.Sha256, intent.ResultSha256);
        await EfCoordinationPlanningFence.RequireReceiptAsync(read, savedGrant, intent, Token);
        var receipt = await read.ActivityEvents.SingleAsync(e => e.ProjectId == project.Id &&
            e.Kind == "CoordinationArtifactCommitted", Token);
        Assert.Contains(lease.Id, receipt.PayloadJson);
        Assert.DoesNotContain(content, receipt.PayloadJson);
        Assert.Single(await read.Specifications.Where(s => s.ProjectId == project.Id).ToListAsync(Token));
    }

    [Fact]
    public async Task Lifecycle_requires_exact_preview_and_never_reschedules_retained_job()
    {
        var now = DateTimeOffset.UtcNow;
        var project = Project.Create(HexId.New(), "Lifecycle notes", "Keep notes offline", now);
        var interview = new Interview(project.Id, null, [], []);
        interview.CommitTurn(0, null, PlanningScenario.Model, new InterviewReply("Who uses this application?", false), now);
        interview.CommitTurn(1, "Personal use", PlanningScenario.Model, new InterviewReply("Requirements ready for review.", true), now);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.Projects.Add(project);
            context.AddRange(interview.Added);
            await context.SaveChangesAsync(Token);
        }

        var lifecycle = new EfCoordinationPlanningLifecycleStore(db.Contexts, TimeProvider.System);
        CoordinationModel[] pins = [.. CoordinationOperations.ModelRoles(CoordinationPhase.Planning)
            .Select(role => new CoordinationModel(role, PlanningScenario.Model, Sha256Hex.Of("fixture").Value))];
        var preview = await lifecycle.PreviewAsync(project.Id, pins, now.AddHours(1), Token);
        Assert.Equal(CoordinationGrantState.Proposed, preview.State);
        Assert.Equal("NoApprovedGrant", (await lifecycle.AdvanceAsync(project.Id, Token)).Disposition);
        var decision = new CoordinationGrantDecision(preview.Binding.GrantId, preview.Binding.Revision,
            preview.BindingSha256, "APPROVE COORDINATION " + preview.BindingSha256);
        await Assert.ThrowsAsync<DomainException>(() => lifecycle.ApproveAsync(project.Id,
            decision with { BindingSha256 = Sha256Hex.Of("wrong").Value }, pins, Token));
        await Assert.ThrowsAsync<DomainException>(() => lifecycle.ApproveAsync(project.Id, decision,
            [.. pins.Select(pin => pin with { Digest = Sha256Hex.Of("changed").Value })], Token));
        _ = await lifecycle.ApproveAsync(project.Id, decision, pins, Token);
        var first = await lifecycle.AdvanceAsync(project.Id, Token);
        Assert.True(first.Created);
        Assert.NotNull(first.JobId);
        var duplicate = await lifecycle.AdvanceAsync(project.Id, Token);
        Assert.False(duplicate.Created);
        Assert.Equal(first.JobId, duplicate.JobId);

        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Token);
            await Assert.ThrowsAsync<DomainException>(() =>
                EfCoordinationConflictFence.RequireOrdinaryWriteAsync(context, project.Id, false, Token));
            var ordinary = InferenceLease.Start(project.Id, AgentRole.ProductOwner, "specification:1", null,
                PlanningScenario.Model, DateTimeOffset.UtcNow);
            await Assert.ThrowsAsync<DomainException>(() =>
                EfCoordinationConflictFence.RequireLeaseAsync(context, ordinary, Token));
        }

        var jobs = db.Get<IJobStore>();
        var job = await jobs.FindAsync(first.JobId!.Value, Token) ?? throw new InvalidOperationException("Missing job");
        job.Fail(ErrorCode.ModelOutputRejected, false, DateTimeOffset.UtcNow);
        await jobs.SaveAsync(job, null, Token);
        var stopped = await lifecycle.ReadAsync(project.Id, Token);
        Assert.NotNull(stopped);
        Assert.Equal(CoordinationGrantState.Interrupted, stopped.State);
        Assert.Equal(CoordinationStopReason.FailedPredecessor, stopped.StopReason);
        Assert.Equal(CoordinationIntentState.Interrupted, Assert.Single(stopped.Operations).State);
        Assert.Equal("NoApprovedGrant", (await lifecycle.AdvanceAsync(project.Id, Token)).Disposition);
        await using var read = await db.Contexts.CreateDbContextAsync(Token);
        Assert.Equal(1, await read.Jobs.CountAsync(j => j.ProjectId == project.Id, Token));
    }

    [Fact]
    public async Task Reservation_and_job_commit_together_duplicate_wake_does_not_dispatch_and_changed_input_fences_result()
    {
        var now = DateTimeOffset.UtcNow;
        var project = Project.Create(HexId.New(), "Notes", "Keep notes offline", now);
        var interview = new Interview(project.Id, null, [], []);
        interview.CommitTurn(0, null, PlanningScenario.Model, new InterviewReply("Who uses this application?", false), now);
        interview.CommitTurn(1, "Personal use", PlanningScenario.Model, new InterviewReply("Requirements ready for review.", true), now);
        var planning = new PlanningState(project.Id, null, [], []);
        var grant = CoordinationGrant.Propose(new(1, project.Id.Value, HexId.New(), 1, CoordinationPhase.Planning,
            CoordinationPlanning.CaptureBaseline(project, interview, planning, null),
            [.. CoordinationOperations.For(CoordinationPhase.Planning)],
            [.. CoordinationOperations.ModelRoles(CoordinationPhase.Planning).Select(role =>
                new CoordinationModel(role, PlanningScenario.Model, Sha256Hex.Of("fixture").Value))],
            CoordinationGrantBinding.OrdinaryContext, now, now.AddHours(1)));
        grant.Approve(1, grant.BindingSha256, "APPROVE COORDINATION " + grant.BindingSha256, now);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.Projects.Add(project);
            context.AddRange(interview.Added);
            context.CoordinationGrants.Add(grant);
            await context.SaveChangesAsync(Token);
        }

        // Roll back a whole reservation, including the job.
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Token);
            var reserved = await EfCoordinationPlanningFence.ReserveAsync(context, project.Id, grant.Id, 1, grant.BindingSha256, now, Token);
            Assert.True(reserved!.Created);
            await context.SaveChangesAsync(Token);
            await transaction.RollbackAsync(Token);
        }

        JobId id;
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Token);
            Assert.False(await context.Jobs.AnyAsync(j => j.ProjectId == project.Id, Token));
            Assert.False(await context.CoordinationIntents.AnyAsync(i => i.ProjectId == project.Id, Token));
            var reserved = await EfCoordinationPlanningFence.ReserveAsync(context, project.Id, grant.Id, 1, grant.BindingSha256, now, Token);
            Assert.True(reserved!.Created);
            id = reserved.Id;
            await context.SaveChangesAsync(Token);
            await transaction.CommitAsync(Token);
        }

        JobContext running;
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Token);
            var duplicate = await EfCoordinationPlanningFence.ReserveAsync(context, project.Id, grant.Id, 1, grant.BindingSha256, now, Token);
            Assert.False(duplicate!.Created);
            Assert.Equal(id, duplicate.Id);
            var job = await context.Jobs.SingleAsync(j => j.Id == id, Token);
            var queued = new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256);
            var work = await EfCoordinationPlanningFence.RequireAsync(context, queued, false, now, Token);
            Assert.Equal(CoordinationOperation.DraftSpecification, work.Input.Operation);
            Assert.Equal(CoordinationPlanningJob.JobKind, job.Kind);
            job.Admit(now);
            job.Start(now);
            running = queued with { Attempt = 1 };
            await context.SaveChangesAsync(Token);
            await transaction.CommitAsync(Token);
        }

        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Token);
            _ = await EfCoordinationPlanningFence.RequireAsync(context, running, true, now, Token);
            var saved = await EfInterviewStore.LoadAsync(context, project.Id, Token);
            saved.CommitTurn(3, "Changed scope", PlanningScenario.Model, new InterviewReply("What changed in the scope?", true), now);
            context.AddRange(saved.Added);
            await context.SaveChangesAsync(Token);
            await transaction.CommitAsync(Token);
        }

        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Token);
            await Assert.ThrowsAsync<DomainException>(() =>
                EfCoordinationPlanningFence.RequireAsync(context, running, true, now, Token));
            Assert.Equal(1, await context.Jobs.CountAsync(j => j.ProjectId == project.Id, Token));
            Assert.Equal(1, await context.CoordinationIntents.CountAsync(i => i.ProjectId == project.Id, Token));
        }
    }
}
