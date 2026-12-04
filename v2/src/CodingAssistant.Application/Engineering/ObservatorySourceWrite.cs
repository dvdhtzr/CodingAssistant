using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Engineering;

/// <summary>Exact persisted source write linked to an accepted inference, not verification or authorization.</summary>
public sealed record ObservatorySourceWrite(long Sequence, string RunId, string WorkItemId, string LeaseId,
    string PlanSha256, string BeforeSourceSha256, string AfterSourceSha256, string ChangesSha256,
    string ModelDigest, string ResponseSha256)
{
    public string Status => "PersistedNotVerified";
}

public interface IObservatorySourceWriteReader
{
    Task<ObservatorySourceWrite?> ReadAsync(ProjectId project, string leaseId, CancellationToken cancellation);
}
