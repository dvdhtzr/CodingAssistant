using CodingAssistant.Domain.Review;

namespace CodingAssistant.Domain.Tests;

public sealed class RepairRecoveryTests
{
    private static RepairCycleFinding Blocking(string id) => new(id, Grounded: true, Blocking: true);

    private static RepairCycleFinding Ungrounded(string id) => new(id, Grounded: false, Blocking: true);

    private static RepairCycleFinding Advisory(string id) => new(id, Grounded: true, Blocking: false);

    private static IReadOnlyList<RepairProgressOutcome> Cycles(int count, RepairProgressOutcome outcome) =>
        Enumerable.Repeat(outcome, count).ToArray();

    [Fact]
    public void Falling_grounded_blocking_count_is_progress()
    {
        var outcome = RepairProgress.Evaluate([Blocking("A"), Blocking("B"), Blocking("C")], [Blocking("A"), Blocking("B")]);

        Assert.Equal(RepairProgressOutcome.Progress, outcome);
    }

    [Fact]
    public void Holding_grounded_blocking_count_is_no_progress()
    {
        var outcome = RepairProgress.Evaluate([Blocking("A"), Blocking("B")], [Blocking("A"), Blocking("B")]);

        Assert.Equal(RepairProgressOutcome.NoProgress, outcome);
    }

    [Fact]
    public void Rising_grounded_blocking_count_is_no_progress()
    {
        var outcome = RepairProgress.Evaluate([Blocking("A")], [Blocking("A"), Blocking("B")]);

        Assert.Equal(RepairProgressOutcome.NoProgress, outcome);
    }

    [Fact]
    public void Falling_count_with_a_new_grounded_blocking_concern_is_no_progress()
    {
        var outcome = RepairProgress.Evaluate([Blocking("A"), Blocking("B"), Blocking("C")], [Blocking("A"), Blocking("D")]);

        Assert.Equal(RepairProgressOutcome.NoProgress, outcome);
    }

    [Fact]
    public void Ungrounded_findings_never_count_as_progress_or_regression()
    {
        var disappearing = RepairProgress.Evaluate([Blocking("A"), Blocking("B"), Ungrounded("U")], [Blocking("A")]);
        var appearing = RepairProgress.Evaluate([Blocking("A"), Blocking("B")], [Blocking("A"), Blocking("B"), Ungrounded("U")]);

        Assert.Equal(RepairProgressOutcome.Progress, disappearing);
        Assert.Equal(RepairProgressOutcome.NoProgress, appearing);
    }

    [Fact]
    public void Advisory_findings_neither_count_nor_create_a_new_concern()
    {
        var outcome = RepairProgress.Evaluate([Blocking("A"), Blocking("B")], [Blocking("A"), Advisory("X")]);

        Assert.Equal(RepairProgressOutcome.Progress, outcome);
    }

    [Fact]
    public void Without_history_recovery_continues()
    {
        var decision = RepairRecovery.Decide([], alternateStrategyUsed: false);

        Assert.Equal(new RepairRecoveryDecision(RepairRecoveryAction.Continue, RepairEscalationReason.None), decision);
    }

    [Fact]
    public void Progress_continues()
    {
        var decision = RepairRecovery.Decide([RepairProgressOutcome.Progress], alternateStrategyUsed: false);

        Assert.Equal(RepairRecoveryAction.Continue, decision.Action);
    }

    [Fact]
    public void First_no_progress_changes_strategy_once()
    {
        var decision = RepairRecovery.Decide([RepairProgressOutcome.NoProgress], alternateStrategyUsed: false);

        Assert.Equal(RepairRecoveryAction.ChangeStrategy, decision.Action);
    }

    [Fact]
    public void No_progress_after_the_strategy_change_escalates()
    {
        var decision = RepairRecovery.Decide([RepairProgressOutcome.NoProgress], alternateStrategyUsed: true);

        Assert.Equal(new RepairRecoveryDecision(RepairRecoveryAction.Escalate,
            RepairEscalationReason.NoProgressAfterStrategyChange), decision);
    }

    [Fact]
    public void Progress_after_the_strategy_change_continues()
    {
        var decision = RepairRecovery.Decide([RepairProgressOutcome.NoProgress, RepairProgressOutcome.Progress],
            alternateStrategyUsed: true);

        Assert.Equal(RepairRecoveryAction.Continue, decision.Action);
    }

    [Fact]
    public void Productive_repair_continues_beyond_three_cycles()
    {
        var decision = RepairRecovery.Decide(Cycles(4, RepairProgressOutcome.Progress), alternateStrategyUsed: false);

        Assert.Equal(RepairRecoveryAction.Continue, decision.Action);
    }

    [Fact]
    public void Seven_productive_cycles_still_continue()
    {
        var decision = RepairRecovery.Decide(Cycles(7, RepairProgressOutcome.Progress), alternateStrategyUsed: false);

        Assert.Equal(RepairRecoveryAction.Continue, decision.Action);
    }

    [Fact]
    public void Eighth_productive_cycle_spends_the_budget_and_escalates()
    {
        var decision = RepairRecovery.Decide(Cycles(8, RepairProgressOutcome.Progress), alternateStrategyUsed: false);

        Assert.Equal(new RepairRecoveryDecision(RepairRecoveryAction.Escalate, RepairEscalationReason.BudgetExhausted), decision);
    }
}
