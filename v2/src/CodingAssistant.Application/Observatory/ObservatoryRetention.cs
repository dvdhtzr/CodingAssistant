using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Observatory;

public sealed record DiagnosticCleanupResult(int ContentRemoved, int MetadataRemoved, bool HasMore);
public sealed record DiagnosticPurgeResult(string ProjectId, long Revision, int ContentRemoved, int MetadataRemoved, bool HasMore);

/// <summary>Optional qualification-only lifecycle port. No production registration.</summary>
public interface IObservatoryRetention
{
    Task<DiagnosticCleanupResult> CleanupAsync(CancellationToken cancellation);

    Task<DiagnosticPurgeResult> PurgeAsync(ProjectId project, long expectedRevision, string confirmation,
        Func<bool> stillAuthorized, CancellationToken cancellation);
}
