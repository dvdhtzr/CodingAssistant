using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Collaboration;

public sealed record LineageChildInvestigationRequest(string SessionId, StartDelegatedTriageRequest Request);

public sealed record LineageChildInvestigationView(string State, string? Reason, int FindingCount,
    int ClassifiedCount, IReadOnlyList<AdaptiveRemediationView> Plans, IReadOnlyList<string> RepairCandidatePaths)
{
    public bool SourceWriteAuthorized => false;
    public bool ApprovedPlanChanged => false;
    public bool Verified => false;
    public bool ExecutionEnabled => false;
}

public interface ILineageChildInvestigationStore
{
    Task<LineageChildInvestigationRequest?> PrepareNextAsync(ProjectId project, JobId predecessor,
        CancellationToken cancellation);
}

/// <summary>Sequential, bounded finding investigation after both fresh reviews are committed.
/// A failed or interrupted predecessor does not advance, and no plan or source is modified.</summary>
public sealed class LineageChildInvestigationService(ILineageChildInvestigationStore store, DelegatedTriageService triage,
    Lazy<LineageContinuationService> continuation)
{
    internal async Task AdvanceAsync(ProjectId project, JobId predecessor, CancellationToken cancellation)
    {
        var next = await store.PrepareNextAsync(project, predecessor, cancellation);
        if (next is not null)
        {
            _ = await triage.StartAsync(project, next.SessionId, next.Request, cancellation);
        }
        else
        {
            await continuation.Value.AdvanceAsync(project, predecessor, cancellation);
        }
    }
}
