using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Discovery;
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
