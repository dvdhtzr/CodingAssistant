using CodingAssistant.Application.Activity;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

/// <summary>The repair history of one proposal, as the recovery rule needs it.</summary>
public sealed record RepairRecoveryHistory(IReadOnlyList<RepairProgressOutcome> Outcomes, bool AlternateStrategyUsed,
    IReadOnlyList<string> GroundedFindingPaths, bool CycleInFlight = false);

/// <summary>Reads a proposal's repair history. Nothing here decides or writes.</summary>
public interface IRepairRecoveryStore
{
    Task<RepairRecoveryHistory> HistoryAsync(ProjectId project, string proposalId, CancellationToken cancellation);
}

/// <summary>Admits the single alternate-strategy repair cycle, scoped to the given paths.</summary>
public interface IAlternateRepairAdmitter
{
    Task AdmitAsync(ProjectId project, string proposalId, IReadOnlyList<string> paths, CancellationToken cancellation);
}

/// <summary>
/// Applies the deterministic recovery rule to a proposal's repair history. Continue writes nothing. A strategy change
/// admits one alternate cycle scoped to the grounded finding paths. An escalation records one event and admits nothing.
/// Takes no model or agent dependency.
/// </summary>
public sealed class RepairRecoveryService(IRepairRecoveryStore store, IAlternateRepairAdmitter admitter,
    IActivityWriter activity, IActivityNotifier notifier, TimeProvider clock)
{
    public const string StrategyChangedKind = "RepairStrategyChanged";
    public const string EscalatedKind = "RepairEscalated";

    public async Task<RepairRecoveryDecision> RecoverAsync(ProjectId project, string proposalId, CancellationToken cancellation)
    {
        var history = await store.HistoryAsync(project, proposalId, cancellation);
        var decision = RepairRecovery.Decide(history.Outcomes, history.AlternateStrategyUsed);
        switch (decision.Action)
        {
            case RepairRecoveryAction.ChangeStrategy:
                var paths = history.GroundedFindingPaths.Distinct(StringComparer.Ordinal).ToArray();
                if (paths.Length == 0)
                {
                    throw new DomainException(ErrorCode.InvalidState);
                }

                await admitter.AdmitAsync(project, proposalId, paths, cancellation);
                await RecordAsync(project, StrategyChangedKind, cancellation);
                break;
            case RepairRecoveryAction.Escalate:
                await RecordAsync(project, EscalatedKind, cancellation);
                break;
        }

        return decision;
    }

    private async Task RecordAsync(ProjectId project, string kind, CancellationToken cancellation)
    {
        await activity.AppendAsync(ActivityEvent.Create(project, kind, clock.GetUtcNow()), cancellation);
        await notifier.NotifyAsync(project, CancellationToken.None);
    }
}
