using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class CoordinationPersistenceTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly string Hash = Sha256Hex.Of("fixture").Value;

    private static CoordinationGrantBinding Binding(Project project, int revision, DateTimeOffset now) => new(
        1, project.Id.Value, HexId.New(), revision, CoordinationPhase.Planning,
        new(project.Revision, Sha256Hex.Of(project.Objective).Value, 0, null, 0, 0, null, null, null, null, null),
        [.. CoordinationOperations.For(CoordinationPhase.Planning)],
        [.. CoordinationOperations.ModelRoles(CoordinationPhase.Planning).Select(role => new CoordinationModel(role, "fixture:7b", Hash))],
        CoordinationGrantBinding.OrdinaryContext, now, now.AddHours(1));

    private static CoordinationIntentBinding Intent(CoordinationGrant grant, CoordinationOperation operation,
        AgentRole role) => new(1, grant.ProjectId.Value, grant.Id, grant.Revision, grant.BindingSha256,
        operation, Hash, Hash, HexId.New(), role, "fixture:7b", Hash, null);

    private async Task<Project> SeedAsync()
    {
        var project = Project.Create(HexId.New(), "Coordination fixture", "objective", DateTimeOffset.UtcNow);
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        context.Projects.Add(project);
        await context.SaveChangesAsync(Token);
        Assert.False(await context.CoordinationGrants.AnyAsync(g => g.ProjectId == project.Id, Token));
        return project;
    }

    private async Task AddGrantAsync(CoordinationGrant grant)
    {
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        context.CoordinationGrants.Add(grant);
        await context.SaveChangesAsync(Token);
    }

    private async Task AddIntentAsync(CoordinationIntent intent)
    {
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        context.CoordinationIntents.Add(intent);
        await context.SaveChangesAsync(Token);
    }

    [Fact]
    public async Task One_active_grant_and_one_operation_reservation_per_grant()
    {
        var project = await SeedAsync();
        var now = DateTimeOffset.UtcNow;
        var grant = CoordinationGrant.Propose(Binding(project, 1, now));
        grant.Approve(1, grant.BindingSha256, "APPROVE COORDINATION " + grant.BindingSha256, now);
        await AddGrantAsync(grant);
        await Assert.ThrowsAsync<DbUpdateException>(() => AddGrantAsync(CoordinationGrant.Propose(Binding(project, 2, now))));

        var step = Intent(grant, CoordinationOperation.DraftSpecification, AgentRole.ProductOwner);
        var first = CoordinationIntent.Reserve(grant, step, now);
        await AddIntentAsync(first);
        await Assert.ThrowsAsync<DbUpdateException>(() => AddIntentAsync(CoordinationIntent.Reserve(grant,
            step with { JobId = HexId.New(), PredecessorSha256 = Sha256Hex.Of("changed").Value }, now)));
        var second = Intent(grant, CoordinationOperation.RecommendTechnologyStack, AgentRole.SolutionArchitect);
        await Assert.ThrowsAsync<DbUpdateException>(() => AddIntentAsync(CoordinationIntent.Reserve(grant, second, now)));

        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            var saved = await context.CoordinationIntents.SingleAsync(i => i.ProjectId == project.Id, Token);
            Assert.Equal(first.BindingSha256, saved.Binding(grant).Digest());
            saved.Succeed(grant, saved.JobId, 1, Hash, now);
            await context.SaveChangesAsync(Token);
        }

        await AddIntentAsync(CoordinationIntent.Reserve(grant, second, now));
        await Assert.ThrowsAsync<DbUpdateException>(() => AddIntentAsync(CoordinationIntent.Reserve(grant,
            step with { JobId = HexId.New() }, now)));
    }

    [Fact]
    public async Task Revocation_roundtrips_and_cascade_is_project_scoped()
    {
        var project = await SeedAsync();
        var other = await SeedAsync();
        var now = DateTimeOffset.UtcNow;
        var grant = CoordinationGrant.Propose(Binding(project, 1, now));
        grant.Approve(1, grant.BindingSha256, "APPROVE COORDINATION " + grant.BindingSha256, now);
        await AddGrantAsync(grant);
        await AddGrantAsync(CoordinationGrant.Propose(Binding(other, 1, now)));
        var intent = CoordinationIntent.Reserve(grant, Intent(grant, CoordinationOperation.DraftSpecification, AgentRole.ProductOwner), now);
        await AddIntentAsync(intent);

        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            var saved = await context.CoordinationGrants.SingleAsync(g => g.ProjectId == project.Id, Token);
            var operation = await context.CoordinationIntents.SingleAsync(i => i.ProjectId == project.Id, Token);
            Assert.Equal(grant.BindingSha256, saved.Binding().Digest());
            saved.Revoke(saved.Revision, saved.BindingSha256, "REVOKE COORDINATION " + saved.BindingSha256, now);
            operation.Stop(saved, CoordinationIntentState.Cancelled, CoordinationStopReason.OwnerStopped, now);
            await context.SaveChangesAsync(Token);
        }

        await AddGrantAsync(CoordinationGrant.Propose(Binding(project, 2, now)));
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            var doomed = await context.Projects.SingleAsync(p => p.Id == project.Id, Token);
            context.Projects.Remove(doomed);
            await context.SaveChangesAsync(Token);
        }

        await using var readback = await db.Contexts.CreateDbContextAsync(Token);
        Assert.False(await readback.CoordinationGrants.AnyAsync(g => g.ProjectId == project.Id, Token));
        Assert.False(await readback.CoordinationIntents.AnyAsync(i => i.ProjectId == project.Id, Token));
        Assert.True(await readback.CoordinationGrants.AnyAsync(g => g.ProjectId == other.Id, Token));
    }
}
