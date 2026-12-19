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
        return new RepairRecoveryReadback(history.Outcomes, history.AlternateStrategyUsed, history.GroundedFindingPaths,
            history.Decide(), history.CycleInFlight, history.Stopped, history.LatestRunId, history.LatestSourceSha256);
    }
}

public sealed record RepairRecoveryReadback(IReadOnlyList<RepairProgressOutcome> Outcomes, bool AlternateStrategyUsed,
    IReadOnlyList<string> GroundedFindingPaths, RepairRecoveryDecision Decision, bool CycleInFlight = false,
    RepairRecoveryStop? Stopped = null,
    string? LatestRunId = null, string? LatestSourceSha256 = null);
