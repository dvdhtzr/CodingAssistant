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

    /// <summary>A second outline, so a re-approved plan has a different package set from <see cref="PlanningScenario.Outline"/>.</summary>
    private static readonly ImplementationOutline Replanned = new("Rebuild the notes app around a search box.",
        [
            new ImplementationWorkItem("search-box", "Search box", "Add a search box above the notes list.", [],
                ["Typing filters the notes"]),
        ],
        ["Open the page and search for a note"], []);

    /// <summary>A project with an approved interview and an approved plan, so a work plan graph can be initialized.</summary>
    private Task<ProjectId> SeedPlannedProjectAsync() => SeedProjectAsync(PlanningScenario.ApprovedPlan);

    /// <summary>A project whose only plan is proposed and not yet approved.</summary>
    private Task<ProjectId> SeedProposedProjectAsync() => SeedProjectAsync(PlanningScenario.Planned);

    private async Task<ProjectId> SeedProjectAsync(Func<PlanningState, DateTimeOffset, ImplementationPlan> plan)
    {
        var project = Project.Create(HexId.New(), "Work plan", "objective", Now);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.Projects.Add(project);
            context.AddRange(PlanningScenario.ApprovedInterview(project.Id, Now).Added);
            await context.SaveChangesAsync(Token);
        }

        await db.Get<IPlanningStore>().UpdateAsync(project.Id, ErrorCode.StaleImplementationPlan, state =>
            (plan(state, Now),
             (IReadOnlyList<ActivityEvent>)[ActivityEvent.Create(project.Id, "PlanProposed", Now)]), Token);
        return project.Id;
    }

    /// <summary>Proposes the replanned outline over the current plan and, when asked, approves it.</summary>
    private async Task<ImplementationPlan> ReplanAsync(ProjectId project, bool approve)
    {
        return await db.Get<IPlanningStore>().UpdateAsync(project, ErrorCode.StaleImplementationPlan, state =>
        {
            var spec = state.Specification!;
            var proposed = state.ProposePlan(state.LatestPlan!.Revision, spec.Version, spec.Sha256, state.Architecture.Sha256,
                PlanningScenario.Model, Replanned, Now);
            var plan = approve
                ? state.ApprovePlan(proposed.Revision, proposed.PlanSha256, "APPROVE " + proposed.PlanSha256, Now)
                : proposed;
            return (plan, (IReadOnlyList<ActivityEvent>)[ActivityEvent.Create(project, "PlanProposed", Now)]);
        }, Token);
    }

    [Fact]
    public async Task Work_plan_of_a_project_whose_plan_is_only_proposed_is_refused_as_invalid_state()
    {
        var project = await SeedProposedProjectAsync();

        var error = await Assert.ThrowsAsync<DomainException>(() => Store.CurrentAsync(project, Token));

        Assert.Equal(ErrorCode.InvalidState.Code, error.Message);
    }

    [Fact]
    public async Task Work_plan_is_refused_while_a_new_plan_awaits_approval_and_the_old_revisions_stay_stored()
    {
        var project = await SeedPlannedProjectAsync();
        var initial = (await Store.CurrentAsync(project, Token)).Graph;
        await AppendAsync(project, Prioritized(initial, initial.Packages[0].Id, 4));

        await ReplanAsync(project, approve: false);

        var error = await Assert.ThrowsAsync<DomainException>(() => Store.CurrentAsync(project, Token));
        Assert.Equal(ErrorCode.InvalidState.Code, error.Message);
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        Assert.Equal(1, context.WorkPlanRevisions.Count(r => r.ProjectId == project));
    }

    [Fact]
    public async Task A_newly_approved_plan_starts_a_fresh_graph_at_revision_zero_from_its_own_outline()
    {
        var project = await SeedPlannedProjectAsync();
        var initial = (await Store.CurrentAsync(project, Token)).Graph;
        await AppendAsync(project, Prioritized(initial, initial.Packages[0].Id, 4));

        var replanned = await ReplanAsync(project, approve: true);

        var snapshot = await Store.CurrentAsync(project, Token);
        Assert.Equal(replanned.PlanSha256, snapshot.PlanSha256);
        Assert.Equal(0, snapshot.Graph.Revision);
        Assert.Equal(["search-box"], snapshot.Graph.Packages.Select(p => p.Id));
    }

    [Fact]
    public async Task A_newly_approved_plan_appends_its_own_revision_one_without_reading_the_old_plans_rows()
    {
        var project = await SeedPlannedProjectAsync();
        var initial = (await Store.CurrentAsync(project, Token)).Graph;
        await AppendAsync(project, Prioritized(initial, initial.Packages[0].Id, 4));
        await ReplanAsync(project, approve: true);
        var fresh = (await Store.CurrentAsync(project, Token)).Graph;

        await AppendAsync(project, Prioritized(fresh, "search-box", 2));

        var current = (await Store.CurrentAsync(project, Token)).Graph;
        Assert.Equal(1, current.Revision);
        Assert.Equal(2, current.Package("search-box").Priority);
    }

    [Fact]
    public async Task Append_bound_to_a_plan_that_is_no_longer_the_approved_plan_is_refused_and_writes_nothing()
    {
        var project = await SeedPlannedProjectAsync();
        var snapshot = await Store.CurrentAsync(project, Token);
        await ReplanAsync(project, approve: true);

        var error = await Assert.ThrowsAsync<DomainException>(() => Store.AppendAsync(project, snapshot.PlanSha256,
            Prioritized(snapshot.Graph, snapshot.Graph.Packages[0].Id, 4), Token));

        Assert.Equal(ErrorCode.StaleImplementationPlan.Code, error.Message);
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        Assert.Equal(0, context.WorkPlanRevisions.Count(r => r.ProjectId == project));
    }

    /// <summary>Appends under the plan the store currently reports as approved.</summary>
    private async Task AppendAsync(ProjectId project, WorkPlanGraph graph) =>
        await Store.AppendAsync(project, (await Store.CurrentAsync(project, Token)).PlanSha256, graph, Token);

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

        await AppendAsync(project, Prioritized(initial, packageId, 3));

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
        await AppendAsync(project, first);

        await AppendAsync(project, first.Reorganize([new Suspend(packageId)], first.Revision));

        var current = (await Store.CurrentAsync(project, Token)).Graph;
        Assert.Equal(2, current.Revision);
    }

    [Fact]
    public async Task Second_append_at_an_existing_revision_is_refused_as_stale_and_leaves_the_first_in_place()
    {
        var project = await SeedPlannedProjectAsync();
        var initial = (await Store.CurrentAsync(project, Token)).Graph;
        var packageId = initial.Packages[0].Id;
        await AppendAsync(project, Prioritized(initial, packageId, 2));

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            AppendAsync(project, Prioritized(initial, packageId, 5)));

        Assert.Equal(ErrorCode.StaleRevision.Code, error.Message);
        Assert.Equal(2, (await Store.CurrentAsync(project, Token)).Graph.Package(packageId).Priority);
    }

    [Fact]
    public async Task Revisions_are_isolated_by_project()
    {
        var owner = await SeedPlannedProjectAsync();
        var other = await SeedPlannedProjectAsync();
        var initial = (await Store.CurrentAsync(owner, Token)).Graph;
        await AppendAsync(owner, Prioritized(initial, initial.Packages[0].Id, 1));

        Assert.Equal(0, (await Store.CurrentAsync(other, Token)).Graph.Revision);
    }
}
