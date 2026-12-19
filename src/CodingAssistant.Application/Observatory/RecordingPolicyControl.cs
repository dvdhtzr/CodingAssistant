using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Observatory;

/// <summary>Optional qualification-only owner consent capability, independent of capture and execution.</summary>
public interface IRecordingPolicyControl
{
    Task<RecordingPolicy> ChangeAsync(ProjectId project, long expectedRevision, RecordingLevel level,
        string confirmation, Func<bool> stillAuthorized, CancellationToken cancellation);
}
