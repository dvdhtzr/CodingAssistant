using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Delegation;
using CodingAssistant.Application.Discovery;
using CodingAssistant.Application.Planning;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class PlanningStoreTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IPlanningStore Store => db.Get<IPlanningStore>();

    private async Task<ProjectId> SeedAsync()
    {
        var project = Project.Create(HexId.New(), "Planning", "objective", Now);
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        context.Projects.Add(project);
        context.AddRange(PlanningScenario.ApprovedInterview(project.Id, Now).Added);
        await context.SaveChangesAsync(Token);
        return project.Id;
    }

    [Fact]
    public async Task Decisions_and_plan_round_trip_with_their_activity()
    {
        var projectId = await SeedAsync();

        var saved = await Store.UpdateAsync(projectId, ErrorCode.StaleImplementationPlan, state =>
        {
            var plan = PlanningScenario.Planned(state, Now);
            return (plan, (IReadOnlyList<ActivityEvent>)[ActivityEvent.Create(projectId, "PlanProposed", Now)]);
        }, Token);
        var loaded = await Store.LoadAsync(projectId, Token);
        var activity = await db.Get<IActivityReader>().ReadKindsAsync(projectId, ["PlanProposed"], 10, Token);

        Assert.True(loaded.Architecture.Ready);
        Assert.Equal(PlanningScenario.Options, loaded.LatestDecisions[0].Options);
        var plan = Assert.Single(loaded.Plans);
        Assert.Equal((saved.PlanSha256, saved.ArchitectureSha256), (plan.PlanSha256, loaded.Architecture.Sha256));
        Assert.Equal(PlanningScenario.Outline.Tasks.Select(t => t.Id), plan.Outline.Tasks.Select(t => t.Id));
        Assert.True(loaded.IsCurrent(plan));
        Assert.Single(activity);
    }

    [Fact]
    public async Task Two_simultaneous_reviews_of_one_proposal_cannot_both_succeed()
    {
        var projectId = await SeedAsync();
        var decision = await Store.UpdateAsync(projectId, ErrorCode.StaleDecision, state => (state.ProposeDecision(
            PlanningScenario.Proposal(state.Specification!, "technology-stack"), ErrorCode.InvalidInput, Now),
            (IReadOnlyList<ActivityEvent>)[]), Token);
        var hash = decision.ProposalSha256;

        // The first review holds its loaded state until the second has had time to run. The write
        // transaction (or, failing that, the status concurrency token) must stop both from saving.
        Task<ArchitectureDecision>? second = null;
        var first = Attempt(() => Store.UpdateAsync(projectId, ErrorCode.StaleDecision, state =>
        {
            // On its own thread: SQLite's BEGIN IMMEDIATE blocks the caller while the first holds the write lock.
            second = Task.Run(() => Store.UpdateAsync(projectId, ErrorCode.StaleDecision, other => (other.ReviewDecision(
                "technology-stack", 1, hash, "Defer", null, "DEFER " + hash, Now), (IReadOnlyList<ActivityEvent>)[]), Token));
            SpinWait.SpinUntil(() => second.IsCompleted, TimeSpan.FromMilliseconds(500));
            return (state.ReviewDecision("technology-stack", 1, hash, "Approve", "static-site", "APPROVE " + hash, Now),
                (IReadOnlyList<ActivityEvent>)[]);
        }, Token));
        var firstOutcome = await first;
        var outcomes = new[] { firstOutcome, await Attempt(() => second!) };

        Assert.Single(outcomes, o => o is null);
        Assert.Single(outcomes, o => o == ErrorCode.StaleDecision);
        var stored = Assert.Single((await Store.LoadAsync(projectId, Token)).LatestDecisions);
        Assert.NotEqual(ArchitectureDecisionStatus.Proposed, stored.Status);
    }

    [Fact]
    public async Task A_specification_change_after_loading_is_seen_inside_the_save()
    {
        var projectId = await SeedAsync();
        await Store.UpdateAsync(projectId, ErrorCode.StaleDecision,
            state => (PlanningScenario.Approved(state, Now), (IReadOnlyList<ActivityEvent>)[]), Token);
        var before = await Store.LoadAsync(projectId, Token);
        var spec = before.Specification!;
        var architecture = before.Architecture.Sha256;

        // The owner answers another question while the Technical Lead is thinking: the specification is superseded.
        await db.Get<IInterviewStore>().UpdateAsync(projectId, interview =>
        {
            interview.CommitTurn(interview.LastSequence, "Add tags too.", PlanningScenario.Model,
                new InterviewReply("Which tags matter?", false), Now);
            return (true, (IReadOnlyList<ActivityEvent>)[]);
        }, Token);
        var error = await Assert.ThrowsAsync<DomainException>(() => Store.UpdateAsync(projectId,
            ErrorCode.StaleImplementationPlan, state => (state.ProposePlan(0, spec.Version, spec.Sha256, architecture,
                PlanningScenario.Model, PlanningScenario.Outline, Now), (IReadOnlyList<ActivityEvent>)[]), Token));

        Assert.Equal(ErrorCode.SpecificationNotApproved, error.Error);
        Assert.Empty((await Store.LoadAsync(projectId, Token)).Plans);
    }

    private static async Task<ErrorCode?> Attempt(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (DomainException exception)
        {
            return exception.Error;
        }
    }
}

public sealed class DelegationStoreTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IDelegationStore Store => db.Get<IDelegationStore>();

    private async Task<(ProjectId Id, string PlanSha)> SeedAsync()
    {
        var project = Project.Create(HexId.New(), "Delegation", "objective", Now);
        var interview = PlanningScenario.ApprovedInterview(project.Id, Now);
        var planning = new PlanningState(project.Id, interview.ApprovedSpecification, [], []);
        var plan = PlanningScenario.ApprovedPlan(planning, Now);
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        context.Projects.Add(project);
        context.AddRange(interview.Added);
        context.AddRange(planning.Added);
        await context.SaveChangesAsync(Token);
        return (project.Id, plan.PlanSha256);
    }

    [Fact]
    public async Task Policy_round_trips_and_is_checked_against_the_stored_plan()
    {
        var (id, planSha) = await SeedAsync();

        var proposed = await Store.UpdateAsync(id, state =>
            (state.Propose(0, planSha, ["WriteSource", "SendMessage"], Now), (IReadOnlyList<ActivityEvent>)[]), Token);
        var loaded = await Store.LoadAsync(id, Token);

        var policy = Assert.Single(loaded.History);
        Assert.Equal((proposed.PolicySha256, true), (policy.PolicySha256, loaded.IsCurrent(policy)));
        Assert.Equal([DelegatedOperation.SendMessage, DelegatedOperation.WriteSource], policy.Operations);
    }

    [Fact]
    public async Task Two_proposals_for_the_same_revision_cannot_both_be_saved()
    {
        var (id, planSha) = await SeedAsync();

        // As in the planning race test: the first proposal holds its loaded state while the second runs.
        Task<DelegationPolicy>? second = null;
        var first = await Attempt(() => Store.UpdateAsync(id, state =>
        {
            second = Task.Run(() => Store.UpdateAsync(id, other =>
                (other.Propose(0, planSha, ["SendMessage"], Now), (IReadOnlyList<ActivityEvent>)[]), Token));
            SpinWait.SpinUntil(() => second.IsCompleted, TimeSpan.FromMilliseconds(500));
            return (state.Propose(0, planSha, ["WriteSource"], Now), (IReadOnlyList<ActivityEvent>)[]);
        }, Token));
        var outcomes = new[] { first, await Attempt(() => second!) };

        Assert.Single(outcomes, o => o is null);
        Assert.Single(outcomes, o => o == ErrorCode.StaleDelegationPolicy);
        Assert.Single((await Store.LoadAsync(id, Token)).History);
    }

    private static async Task<ErrorCode?> Attempt(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (DomainException exception)
        {
            return exception.Error;
        }
    }
}
