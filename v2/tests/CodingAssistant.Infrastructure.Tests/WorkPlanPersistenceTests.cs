using CodingAssistant.Application.Planning;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class WorkPlanPersistenceTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IWorkPlanStore Store => db.Get<IWorkPlanStore>();

    /// <summary>A project with an approved interview and a proposed plan, so a work plan graph can be initialized.</summary>
    private async Task<ProjectId> SeedPlannedProjectAsync()
    {
        var project = Project.Create(HexId.New(), "Work plan", "objective", Now);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.Projects.Add(project);
            context.AddRange(PlanningScenario.ApprovedInterview(project.Id, Now).Added);
            await context.SaveChangesAsync(Token);
        }

        await db.Get<IPlanningStore>().UpdateAsync(project.Id, ErrorCode.StaleImplementationPlan, state =>
            (PlanningScenario.Planned(state, Now),
             (IReadOnlyList<ActivityEvent>)[ActivityEvent.Create(project.Id, "PlanProposed", Now)]), Token);
        return project.Id;
    }

    private static WorkPlanGraph Prioritized(WorkPlanGraph graph, string packageId, int priority) =>
        graph.Reorganize([new SetPriority(packageId, priority)], graph.Revision);

    [Fact]
    public async Task Before_any_reorganization_the_current_graph_is_revision_zero_for_the_latest_plan()
    {
        var project = await SeedPlannedProjectAsync();
        var planned = await db.Get<IPlanningStore>().LoadAsync(project, Token);

        var snapshot = await Store.CurrentAsync(project, Token);

        Assert.Equal(0, snapshot.Graph.Revision);
        Assert.NotEmpty(snapshot.Graph.Packages);
        Assert.Equal(planned.LatestPlan!.PlanSha256, snapshot.PlanSha256);
    }

    [Fact]
    public async Task Appended_revision_becomes_the_current_graph_and_reads_back_its_priority()
    {
        var project = await SeedPlannedProjectAsync();
        var initial = (await Store.CurrentAsync(project, Token)).Graph;
        var packageId = initial.Packages[0].Id;

        await Store.AppendAsync(project, Prioritized(initial, packageId, 3), Token);

        var current = (await Store.CurrentAsync(project, Token)).Graph;
        Assert.Equal(1, current.Revision);
        Assert.Equal(3, current.Package(packageId).Priority);
    }

    [Fact]
    public async Task Only_the_latest_of_several_revisions_is_current()
    {
        var project = await SeedPlannedProjectAsync();
        var initial = (await Store.CurrentAsync(project, Token)).Graph;
        var packageId = initial.Packages[0].Id;
        var first = Prioritized(initial, packageId, 2);
        await Store.AppendAsync(project, first, Token);

        await Store.AppendAsync(project, first.Reorganize([new Suspend(packageId)], first.Revision), Token);

        var current = (await Store.CurrentAsync(project, Token)).Graph;
        Assert.Equal(2, current.Revision);
    }

    [Fact]
    public async Task Second_append_at_an_existing_revision_is_refused_as_stale_and_leaves_the_first_in_place()
    {
        var project = await SeedPlannedProjectAsync();
        var initial = (await Store.CurrentAsync(project, Token)).Graph;
        var packageId = initial.Packages[0].Id;
        await Store.AppendAsync(project, Prioritized(initial, packageId, 2), Token);

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            Store.AppendAsync(project, Prioritized(initial, packageId, 5), Token));

        Assert.Equal(ErrorCode.StaleRevision.Code, error.Message);
        Assert.Equal(2, (await Store.CurrentAsync(project, Token)).Graph.Package(packageId).Priority);
    }

    [Fact]
    public async Task Revisions_are_isolated_by_project()
    {
        var owner = await SeedPlannedProjectAsync();
        var other = await SeedPlannedProjectAsync();
        var initial = (await Store.CurrentAsync(owner, Token)).Graph;
        await Store.AppendAsync(owner, Prioritized(initial, initial.Packages[0].Id, 1), Token);

        Assert.Equal(0, (await Store.CurrentAsync(other, Token)).Graph.Revision);
    }
}
