using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Activity;

/// <summary>Reads a project's activity events in sequence order.</summary>
public interface IActivityReader
{
    Task<IReadOnlyList<ActivityEvent>> ReadAfterAsync(ProjectId projectId, long afterSequence, int limit,
        ActivityCategory? category, CancellationToken cancellation);

    /// <summary>Events of the given kinds, oldest first.</summary>
    Task<IReadOnlyList<ActivityEvent>> ReadKindsAsync(ProjectId projectId, IReadOnlyCollection<string> kinds, int limit,
        CancellationToken cancellation);
}

/// <summary>Appends a standalone activity event (one that does not accompany another state change).</summary>
public interface IActivityWriter
{
    Task AppendAsync(ActivityEvent activity, CancellationToken cancellation);
}

/// <summary>Optional bounded pair-write capability for adjacent Observatory observations.
/// Both rows belong to the same invocation; implementations commit them atomically.</summary>
public interface IObservatoryObservationPairWriter
{
    Task AppendPairAsync(ActivityEvent first, ActivityEvent second, CancellationToken cancellation);
}

/// <summary>Optional atomic batch of two or three adjacent, metadata-only observations
/// from the same invocation. No authoritative activity may be included.</summary>
public interface IObservatoryObservationBatchWriter
{
    Task AppendBatchAsync(IReadOnlyList<ActivityEvent> observations, CancellationToken cancellation);
}

/// <summary>
/// Tells live clients that a project has new events. A hint only: clients then read
/// <see cref="IActivityReader"/>, which is the source of truth.
/// </summary>
public interface IActivityNotifier
{
    Task NotifyAsync(ProjectId projectId, CancellationToken cancellation);
}
