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

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static (RepairRecoveryService Service, FakeStore Store, RecordingAdmitter Admitter, List<ActivityEvent> Activity,
        Notifier Notifier) Build(RepairRecoveryHistory history)
    {
        var store = new FakeStore(history);
        var admitter = new RecordingAdmitter();
        var activity = new List<ActivityEvent>();
        var notifier = new Notifier();
        var service = new RepairRecoveryService(store, admitter, new ActivityList(activity), notifier, TimeProvider.System);
        return (service, store, admitter, activity, notifier);
    }

    [Fact]
    public async Task Progress_continues_and_writes_nothing_and_admits_nothing()
    {
        var (service, _, admitter, activity, notifier) = Build(new([RepairProgressOutcome.Progress], false, ["index.html"]));

        var decision = await service.RecoverAsync(Project, Proposal, Token);

        Assert.Equal(RepairRecoveryAction.Continue, decision.Action);
        Assert.Empty(admitter.Admitted);
        Assert.Empty(activity);
        Assert.Equal(0, notifier.Count);
    }

    [Fact]
    public async Task First_no_progress_admits_one_alternate_cycle_scoped_to_the_distinct_grounded_paths()
    {
        var (service, _, admitter, activity, notifier) = Build(new([RepairProgressOutcome.NoProgress], false,
            ["index.html", "app.js", "index.html"]));

        var decision = await service.RecoverAsync(Project, Proposal, Token);

        Assert.Equal(RepairRecoveryAction.ChangeStrategy, decision.Action);
        var admission = Assert.Single(admitter.Admitted);
        Assert.Equal(Proposal, admission.ProposalId);
        Assert.Equal(["index.html", "app.js"], admission.Paths);
        Assert.Equal(["RepairStrategyChanged"], activity.Select(e => e.Kind));
        Assert.Equal(1, notifier.Count);
    }

    [Fact]
    public async Task Strategy_change_without_any_grounded_path_is_refused_and_writes_nothing()
    {
        var (service, _, admitter, activity, notifier) = Build(new([RepairProgressOutcome.NoProgress], false, []));

        var error = await Assert.ThrowsAsync<DomainException>(() => service.RecoverAsync(Project, Proposal, Token));

        Assert.Equal(ErrorCode.InvalidState.Code, error.Message);
        Assert.Empty(admitter.Admitted);
        Assert.Empty(activity);
        Assert.Equal(0, notifier.Count);
    }

    [Fact]
    public async Task No_progress_after_the_strategy_change_escalates_once_and_admits_nothing()
    {
        var (service, _, admitter, activity, notifier) = Build(new([RepairProgressOutcome.NoProgress], true, ["index.html"]));

        var decision = await service.RecoverAsync(Project, Proposal, Token);

        Assert.Equal(new RepairRecoveryDecision(RepairRecoveryAction.Escalate,
            RepairEscalationReason.NoProgressAfterStrategyChange), decision);
        Assert.Empty(admitter.Admitted);
        Assert.Equal(["RepairEscalated"], activity.Select(e => e.Kind));
        Assert.Equal(1, notifier.Count);
    }

    [Fact]
    public async Task Exhausted_budget_escalates_with_its_reason_and_admits_nothing()
    {
        var (service, _, admitter, activity, _) = Build(new(Enumerable.Repeat(RepairProgressOutcome.Progress, 8).ToArray(),
            false, ["index.html"]));

        var decision = await service.RecoverAsync(Project, Proposal, Token);

        Assert.Equal(new RepairRecoveryDecision(RepairRecoveryAction.Escalate, RepairEscalationReason.BudgetExhausted), decision);
        Assert.Empty(admitter.Admitted);
        Assert.Equal(["RepairEscalated"], activity.Select(e => e.Kind));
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

    private sealed class FakeStore(RepairRecoveryHistory history) : IRepairRecoveryStore
    {
        public Task<RepairRecoveryHistory> HistoryAsync(ProjectId project, string proposalId, CancellationToken cancellation) =>
            Task.FromResult(history);
    }

    private sealed class RecordingAdmitter : IAlternateRepairAdmitter
    {
        public List<(string ProposalId, IReadOnlyList<string> Paths)> Admitted { get; } = [];

        public Task AdmitAsync(ProjectId project, string proposalId, IReadOnlyList<string> paths, CancellationToken cancellation)
        {
            Admitted.Add((proposalId, paths));
            return Task.CompletedTask;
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
