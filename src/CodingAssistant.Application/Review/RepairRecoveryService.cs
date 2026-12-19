using CodingAssistant.Application.Activity;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

/// <summary>
/// The repair history of one proposal, as the recovery rule needs it. The latest run and its source identify the
/// repaired child whose review would seed an alternate-strategy proposal.
/// </summary>
public sealed record RepairRecoveryHistory(IReadOnlyList<RepairProgressOutcome> Outcomes, bool AlternateStrategyUsed,
    IReadOnlyList<string> GroundedFindingPaths, bool CycleInFlight = false, string? LatestRunId = null,
    string? LatestSourceSha256 = null, RepairRecoveryStop? Stopped = null)
{
    public RepairRecoveryDecision Decide() => Stopped is not null
        ? new(RepairRecoveryAction.Escalate, Stopped.Reason)
        : CycleInFlight
            ? new(RepairRecoveryAction.Continue, RepairEscalationReason.None)
            : RepairRecovery.Decide(Outcomes, AlternateStrategyUsed);
}

/// <summary>Reads a proposal's repair history. Nothing here decides or writes.</summary>
public interface IRepairRecoveryStore
{
    Task<RepairRecoveryHistory> HistoryAsync(ProjectId project, string proposalId, CancellationToken cancellation);

    /// <summary>The proposal whose repair cycle produced the given child run, or null when no repair cycle did.</summary>
    Task<string?> OriginProposalAsync(ProjectId project, string childRunId, CancellationToken cancellation);
}

/// <summary>How far the alternate-strategy preparation of a child run has got. Each stage is reached only by the owner-free steps.</summary>
public enum AlternateRepairStage
{
    ReviewStarted,
    AwaitingReview,
    ProposalReady,
}

/// <summary>The child run's lead review and, once it completes, the proposal the owner classifies and admits from.</summary>
public sealed record AlternateRepairPreparation(AlternateRepairStage Stage, string ReviewId, string? ProposalId = null);

/// <summary>
/// Starts or resumes the lead review of the repaired child run and, when that review is complete, its proposal. It
/// never classifies findings and never admits a repair cycle: those stay with the owner.
/// </summary>
public interface IAlternateRepairPreparer
{
    Task<AlternateRepairPreparation> PrepareAsync(ProjectId project, string childRunId, string childSourceSha256,
        CancellationToken cancellation);
}

/// <summary>
/// Applies the deterministic recovery rule to a proposal's repair history. Continue writes nothing. A strategy change
/// prepares the repaired child run for owner review. An escalation records one event and prepares nothing.
/// Takes no model or agent dependency.
/// </summary>
public sealed class RepairRecoveryService(IRepairRecoveryStore store, IAlternateRepairPreparer preparer,
    IActivityWriter activity, IActivityNotifier notifier, TimeProvider clock)
{
    public const string StrategyChangedKind = "RepairStrategyChanged";
    public const string EscalatedKind = "RepairEscalated";
    public const string RefusedKind = "RepairRecoveryRefused";

    public async Task<RepairRecoveryDecision> RecoverAsync(ProjectId project, string proposalId, CancellationToken cancellation)
    {
        var history = await store.HistoryAsync(project, proposalId, cancellation);
        var decision = history.Decide();
        switch (decision.Action)
        {
            case RepairRecoveryAction.ChangeStrategy:
                var paths = history.GroundedFindingPaths.Distinct(StringComparer.Ordinal).ToArray();
                if (paths.Length == 0)
                {
                    throw new DomainException(ErrorCode.InvalidState);
                }

                if (history.LatestRunId is null || history.LatestSourceSha256 is null)
                {
                    throw new DomainException(ErrorCode.InvalidState);
                }

                var preparation = await preparer.PrepareAsync(project, history.LatestRunId, history.LatestSourceSha256,
                    cancellation);
                if (preparation.Stage == AlternateRepairStage.ReviewStarted)
                {
                    await RecordAsync(project, StrategyChangedKind, cancellation);
                }

                break;
            case RepairRecoveryAction.Escalate:
                await RecordAsync(project, EscalatedKind, cancellation);
                break;
        }

        return decision;
    }

    /// <summary>
    /// Recovers a proposal after an event that is already stored (a completed recheck or lead review). A refused recovery
    /// is recorded instead of thrown, so the completed event keeps its result.
    /// </summary>
    public async Task RecoverAfterCompletionAsync(ProjectId project, string proposalId, CancellationToken cancellation)
    {
        try
        {
            _ = await RecoverAsync(project, proposalId, cancellation);
        }
        catch (DomainException)
        {
            await RecordAsync(project, RefusedKind, cancellation);
        }
    }

    /// <summary>
    /// Called once a lead review has completed. A run that no repair cycle produced has nothing to recover.
    /// </summary>
    public async Task ReviewCompletedAsync(ProjectId project, string childRunId, CancellationToken cancellation)
    {
        var origin = await store.OriginProposalAsync(project, childRunId, cancellation);
        if (origin is not null)
        {
            await RecoverAfterCompletionAsync(project, origin, cancellation);
        }
    }

    private async Task RecordAsync(ProjectId project, string kind, CancellationToken cancellation)
    {
        await activity.AppendAsync(ActivityEvent.Create(project, kind, clock.GetUtcNow()), cancellation);
        await notifier.NotifyAsync(project, CancellationToken.None);
    }
}
