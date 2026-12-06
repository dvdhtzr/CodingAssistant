namespace CodingAssistant.Domain.Review;

/// <summary>A finding seen by a repair cycle. Only grounded blocking findings count toward progress.</summary>
public sealed record RepairCycleFinding(string Id, bool Grounded, bool Blocking);

public enum RepairProgressOutcome
{
    Progress,
    NoProgress,
}

public enum RepairRecoveryAction
{
    Continue,
    ChangeStrategy,
    Escalate,
}

public enum RepairEscalationReason
{
    None,
    NoProgressAfterStrategyChange,
    BudgetExhausted,
    RepairCycleUnsuccessful,
    RepairRecheckUnsuccessful,
}

public sealed record RepairRecoveryDecision(RepairRecoveryAction Action, RepairEscalationReason Reason);

/// <summary>A stopped durable job cannot silently count as an active repair or grant a retry.</summary>
public sealed record RepairRecoveryStop(RepairEscalationReason Reason, string JobState);

/// <summary>
/// Deterministic progress rule for one repair cycle. A cycle makes progress only when the count of grounded blocking
/// findings falls and no new grounded blocking concern appears. Ungrounded and advisory findings are ignored.
/// </summary>
public static class RepairProgress
{
    public static RepairProgressOutcome Evaluate(IReadOnlyList<RepairCycleFinding> previous,
        IReadOnlyList<RepairCycleFinding> current)
    {
        var previousBlocking = previous.Where(IsGroundedBlocking).ToArray();
        var currentBlocking = current.Where(IsGroundedBlocking).ToArray();
        var previousIds = previousBlocking.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var newConcern = currentBlocking.Any(f => !previousIds.Contains(f.Id));

        return currentBlocking.Length < previousBlocking.Length && !newConcern
            ? RepairProgressOutcome.Progress
            : RepairProgressOutcome.NoProgress;
    }

    private static bool IsGroundedBlocking(RepairCycleFinding finding) => finding.Grounded && finding.Blocking;
}

/// <summary>
/// Deterministic recovery rule for one authorization. Continue while progressing, change strategy once on the first
/// no-progress cycle, then escalate. The budget caps the number of cycles. The model never decides this.
/// </summary>
public static class RepairRecovery
{
    /// <summary>The repair budget per authorization (#210: 1 to 8 repairs).</summary>
    public const int Budget = 8;

    public static RepairRecoveryDecision Decide(IReadOnlyList<RepairProgressOutcome> outcomes, bool alternateStrategyUsed)
    {
        if (outcomes.Count >= Budget)
        {
            return new(RepairRecoveryAction.Escalate, RepairEscalationReason.BudgetExhausted);
        }

        if (outcomes.Count == 0 || outcomes[^1] == RepairProgressOutcome.Progress)
        {
            return new(RepairRecoveryAction.Continue, RepairEscalationReason.None);
        }

        return alternateStrategyUsed
            ? new(RepairRecoveryAction.Escalate, RepairEscalationReason.NoProgressAfterStrategyChange)
            : new(RepairRecoveryAction.ChangeStrategy, RepairEscalationReason.None);
    }
}
