using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Activity;

public sealed record InvocationHistoryEntry(string InvocationId, long FirstSequence, long LastSequence, int ObservationCount);

public sealed record InvocationHistoryPage(long Watermark, IReadOnlyList<InvocationHistoryEntry> Invocations, long? NextBefore);

public interface IObservatoryHistoryReader
{
    Task<InvocationHistoryPage> ListAsync(ProjectId project, string? prefix, long? watermark, long? before, int limit,
        CancellationToken cancellation);

    Task<IReadOnlyList<ActivityEvent>> ReadAsync(ProjectId project, string invocationId, long watermark, long after, int limit,
        CancellationToken cancellation);
}

/// <summary>AO4 operational metadata history for the six observed roles. This port is not
/// used by protected capture; the original Software Engineer reader remains separate.</summary>
public interface IObservatoryRoleHistoryReader
{
    Task<InvocationHistoryPage> ListAsync(ProjectId project, string? prefix, long? watermark, long? before, int limit,
        CancellationToken cancellation);

    Task<IReadOnlyList<ActivityEvent>> ReadAsync(ProjectId project, string invocationId, long watermark, long after, int limit,
        CancellationToken cancellation);
}
