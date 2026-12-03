using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

/// <summary>
/// Reads a proposal's recovery state. Read-only: it never admits a cycle or records an event. While a cycle is in
/// flight the decision is Continue, because the in-flight cycle has no outcome yet.
/// </summary>
public sealed class RepairRecoveryReadService(IRepairRecoveryStore store)
{
    public async Task<RepairRecoveryReadback> ReadAsync(ProjectId project, string proposalId, CancellationToken cancellation)
    {
        var history = await store.HistoryAsync(project, proposalId, cancellation);
        var decision = history.CycleInFlight
            ? new RepairRecoveryDecision(RepairRecoveryAction.Continue, RepairEscalationReason.None)
            : RepairRecovery.Decide(history.Outcomes, history.AlternateStrategyUsed);
        return new RepairRecoveryReadback(history.Outcomes, history.AlternateStrategyUsed, history.GroundedFindingPaths, decision);
    }
}

public sealed record RepairRecoveryReadback(IReadOnlyList<RepairProgressOutcome> Outcomes, bool AlternateStrategyUsed,
    IReadOnlyList<string> GroundedFindingPaths, RepairRecoveryDecision Decision);
