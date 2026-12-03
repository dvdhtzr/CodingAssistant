using System.Reflection;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Tests;

public sealed class RepairRecoveryServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    private static readonly ProjectId Project = new(HexId.New());
    private const string Proposal = "proposal-1";
    private const string ChildRun = "child-run-1";
    private static readonly string ChildSha = new('a', 64);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepairRecoveryHistory NoProgressHistory(bool alternateUsed = false, IReadOnlyList<string>? paths = null) =>
        new([RepairProgressOutcome.NoProgress], alternateUsed, paths ?? ["index.html"],
            LatestRunId: ChildRun, LatestSourceSha256: ChildSha);

    private static (RepairRecoveryService Service, RecordingPreparer Preparer, List<ActivityEvent> Activity, Notifier Notifier)
        Build(RepairRecoveryHistory history, AlternateRepairStage stage = AlternateRepairStage.ReviewStarted,
            string? origin = Proposal)
    {
        var store = new FakeStore(history, origin);
        var preparer = new RecordingPreparer(stage);
        var activity = new List<ActivityEvent>();
        var notifier = new Notifier();
        var service = new RepairRecoveryService(store, preparer, new ActivityList(activity), notifier, TimeProvider.System);
        return (service, preparer, activity, notifier);
    }

    [Fact]
    public async Task Progress_continues_and_writes_nothing_and_prepares_nothing()
    {
        var (service, preparer, activity, notifier) = Build(new([RepairProgressOutcome.Progress], false, ["index.html"]));

        var decision = await service.RecoverAsync(Project, Proposal, Token);

        Assert.Equal(RepairRecoveryAction.Continue, decision.Action);
        Assert.Empty(preparer.Calls);
        Assert.Empty(activity);
        Assert.Equal(0, notifier.Count);
    }

    [Fact]
    public async Task First_no_progress_starts_one_lead_review_of_the_child_run_and_records_the_strategy_change()
    {
        var (service, preparer, activity, notifier) = Build(NoProgressHistory());

        var decision = await service.RecoverAsync(Project, Proposal, Token);

        Assert.Equal(RepairRecoveryAction.ChangeStrategy, decision.Action);
        var call = Assert.Single(preparer.Calls);
        Assert.Equal(ChildRun, call.ChildRunId);
        Assert.Equal(ChildSha, call.ChildSourceSha256);
        Assert.Equal(["RepairStrategyChanged"], activity.Select(e => e.Kind));
        Assert.Equal(1, notifier.Count);
    }

    [Fact]
    public async Task Strategy_change_without_any_grounded_path_is_refused_and_writes_nothing()
    {
        var (service, preparer, activity, notifier) = Build(NoProgressHistory(paths: []));

        var error = await Assert.ThrowsAsync<DomainException>(() => service.RecoverAsync(Project, Proposal, Token));

        Assert.Equal(ErrorCode.InvalidState.Code, error.Message);
        Assert.Empty(preparer.Calls);
        Assert.Empty(activity);
        Assert.Equal(0, notifier.Count);
    }

    [Fact]
    public async Task Strategy_change_without_a_child_run_to_review_is_refused_and_writes_nothing()
    {
        var history = new RepairRecoveryHistory([RepairProgressOutcome.NoProgress], false, ["index.html"]);
        var (service, preparer, activity, notifier) = Build(history);

        var error = await Assert.ThrowsAsync<DomainException>(() => service.RecoverAsync(Project, Proposal, Token));

        Assert.Equal(ErrorCode.InvalidState.Code, error.Message);
        Assert.Empty(preparer.Calls);
        Assert.Empty(activity);
        Assert.Equal(0, notifier.Count);
    }

    [Fact]
    public async Task Repeated_recovery_while_the_child_review_is_in_flight_starts_nothing_new()
    {
        var (service, preparer, activity, notifier) = Build(NoProgressHistory(), AlternateRepairStage.AwaitingReview);

        var decision = await service.RecoverAsync(Project, Proposal, Token);

        Assert.Equal(RepairRecoveryAction.ChangeStrategy, decision.Action);
        Assert.Single(preparer.Calls);
        Assert.Empty(activity);
        Assert.Equal(0, notifier.Count);
    }

    [Fact]
    public async Task Repeated_recovery_once_the_child_proposal_exists_starts_nothing_new()
    {
        var (service, preparer, activity, notifier) = Build(NoProgressHistory(), AlternateRepairStage.ProposalReady);

        var decision = await service.RecoverAsync(Project, Proposal, Token);

        Assert.Equal(RepairRecoveryAction.ChangeStrategy, decision.Action);
        Assert.Single(preparer.Calls);
        Assert.Empty(activity);
        Assert.Equal(0, notifier.Count);
    }

    [Fact]
    public async Task No_progress_after_the_strategy_change_escalates_once_and_prepares_nothing()
    {
        var (service, preparer, activity, notifier) = Build(NoProgressHistory(alternateUsed: true));

        var decision = await service.RecoverAsync(Project, Proposal, Token);

        Assert.Equal(new RepairRecoveryDecision(RepairRecoveryAction.Escalate,
            RepairEscalationReason.NoProgressAfterStrategyChange), decision);
        Assert.Empty(preparer.Calls);
        Assert.Equal(["RepairEscalated"], activity.Select(e => e.Kind));
        Assert.Equal(1, notifier.Count);
    }

    [Fact]
    public async Task Exhausted_budget_escalates_with_its_reason_and_prepares_nothing()
    {
        var (service, preparer, activity, _) = Build(new(Enumerable.Repeat(RepairProgressOutcome.Progress, 8).ToArray(),
            false, ["index.html"]));

        var decision = await service.RecoverAsync(Project, Proposal, Token);

        Assert.Equal(new RepairRecoveryDecision(RepairRecoveryAction.Escalate, RepairEscalationReason.BudgetExhausted), decision);
        Assert.Empty(preparer.Calls);
        Assert.Equal(["RepairEscalated"], activity.Select(e => e.Kind));
    }

    [Fact]
    public async Task Completed_child_review_recovers_the_origin_proposal_of_its_run()
    {
        var (service, preparer, _, _) = Build(NoProgressHistory());

        await service.ReviewCompletedAsync(Project, ChildRun, Token);

        var call = Assert.Single(preparer.Calls);
        Assert.Equal(ChildRun, call.ChildRunId);
    }

    [Fact]
    public async Task Completed_review_of_a_run_no_repair_cycle_produced_recovers_nothing()
    {
        var (service, preparer, activity, notifier) = Build(NoProgressHistory(), origin: null);

        await service.ReviewCompletedAsync(Project, "unrelated-run", Token);

        Assert.Empty(preparer.Calls);
        Assert.Empty(activity);
        Assert.Equal(0, notifier.Count);
    }

    [Fact]
    public async Task Refused_recovery_after_a_child_review_is_recorded_and_not_thrown()
    {
        var (service, preparer, activity, notifier) = Build(NoProgressHistory(paths: []));

        await service.ReviewCompletedAsync(Project, ChildRun, Token);

        Assert.Empty(preparer.Calls);
        Assert.Equal(["RepairRecoveryRefused"], activity.Select(e => e.Kind));
        Assert.Equal(1, notifier.Count);
    }

    [Fact]
    public void Recovery_service_takes_no_model_or_agent_dependency()
    {
        var parameters = typeof(RepairRecoveryService).GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Single().GetParameters();

        Assert.DoesNotContain(parameters, p =>
            (p.ParameterType.Namespace ?? "").Contains("Inference", StringComparison.Ordinal) ||
            (p.ParameterType.Namespace ?? "").Contains("Agents", StringComparison.Ordinal));
    }

    private sealed class FakeStore(RepairRecoveryHistory history, string? origin) : IRepairRecoveryStore
    {
        public Task<RepairRecoveryHistory> HistoryAsync(ProjectId project, string proposalId, CancellationToken cancellation) =>
            Task.FromResult(history);

        public Task<string?> OriginProposalAsync(ProjectId project, string childRunId, CancellationToken cancellation) =>
            Task.FromResult(origin);
    }

    private sealed class RecordingPreparer(AlternateRepairStage stage) : IAlternateRepairPreparer
    {
        public List<(string ChildRunId, string ChildSourceSha256)> Calls { get; } = [];

        public Task<AlternateRepairPreparation> PrepareAsync(ProjectId project, string childRunId, string childSourceSha256,
            CancellationToken cancellation)
        {
            Calls.Add((childRunId, childSourceSha256));
            return Task.FromResult(new AlternateRepairPreparation(stage, "review-1", stage == AlternateRepairStage.ProposalReady ? "proposal-2" : null));
        }
    }

    private sealed class ActivityList(List<ActivityEvent> events) : IActivityWriter
    {
        public Task AppendAsync(ActivityEvent activity, CancellationToken cancellation)
        {
            events.Add(activity);
            return Task.CompletedTask;
        }
    }

    private sealed class Notifier : IActivityNotifier
    {
        public int Count { get; private set; }

        public Task NotifyAsync(ProjectId project, CancellationToken cancellation)
        {
            Count++;
            return Task.CompletedTask;
        }
    }
}
