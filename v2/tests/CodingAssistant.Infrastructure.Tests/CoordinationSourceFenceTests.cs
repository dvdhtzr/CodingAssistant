using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class CoordinationSourceFenceTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Exact_source_confirmation_reserves_once_and_failed_job_fences_grant()
    {
        var now = DateTimeOffset.UtcNow;
        var project = Project.Create(HexId.New(), "Coordination notes", "Keep notes offline", now);
        var interview = PlanningScenario.ApprovedInterview(project.Id, now);
        var planning = new PlanningState(project.Id, interview.ApprovedSpecification, [], []);
        var plan = PlanningScenario.ApprovedPlan(planning, now);
        CoordinationModel[] pins = [.. CoordinationOperations.ModelRoles(CoordinationPhase.SourceAndReview)
            .Select(role => new CoordinationModel(role, PlanningScenario.Model, Sha256Hex.Of(role.ToString()).Value))];
        var grant = CoordinationGrant.Propose(new(1, project.Id.Value, HexId.New(), 1, CoordinationPhase.SourceAndReview,
            CoordinationPlanning.CaptureBaseline(project, interview, planning, null),
            [.. CoordinationOperations.For(CoordinationPhase.SourceAndReview)], pins,
            CoordinationGrantBinding.OrdinaryContext, now, now.AddHours(1)));
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.Projects.Add(project);
            context.AddRange(interview.Added);
            context.AddRange(planning.Added);
            context.CoordinationGrants.Add(grant);
            await context.SaveChangesAsync(Token);
        }

        var store = new EfEngineeringStore(db.Contexts);
        await Assert.ThrowsAsync<DomainException>(() => store.PreviewCoordinatedSourceAsync(project.Id,
            grant.Id, 1, grant.BindingSha256, pins, now, Token));
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            var saved = await context.CoordinationGrants.SingleAsync(g => g.Id == grant.Id, Token);
            saved.Approve(1, saved.BindingSha256, "APPROVE COORDINATION " + saved.BindingSha256, now);
            await context.SaveChangesAsync(Token);
        }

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

        var jobs = db.Get<IJobStore>();
        var failed = await jobs.FindAsync(first.JobId, Token) ?? throw new InvalidOperationException("Missing job");
        failed.Fail(ErrorCode.DelegationNotAuthorized, false, now);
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

        Task<EfEngineeringStore.CoordinatedSourceReservation> ReserveAsync() =>
            store.ReserveCoordinatedSourceAsync(project.Id, grant.Id, 1, grant.BindingSha256,
                plan.Revision, plan.PlanSha256, preview.Confirmation, pins, now, Token);
    }
}
