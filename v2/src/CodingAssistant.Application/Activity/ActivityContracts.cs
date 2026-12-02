using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Activity;

/// <summary>Reads a project's activity events in sequence order.</summary>
public interface IActivityReader
{
    Task<IReadOnlyList<ActivityEvent>> ReadAfterAsync(ProjectId projectId, long afterSequence, int limit,
        CancellationToken cancellation);
}

/// <summary>
/// Tells live clients that a project has new events. A hint only: clients then read
/// <see cref="IActivityReader"/>, which is the source of truth.
/// </summary>
public interface IActivityNotifier
{
    Task NotifyAsync(ProjectId projectId, CancellationToken cancellation);
}
