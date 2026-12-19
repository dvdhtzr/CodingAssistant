using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Observatory;

public sealed record DiagnosticInventoryEntry(ProtectedCaptureMetadata Capture, DateTimeOffset MetadataExpiresUtc);
public sealed record DiagnosticInventory(string ProjectId, string InvocationId, long PolicyRevision,
    IReadOnlyList<DiagnosticInventoryEntry> Captures, bool HasMore);

/// <summary>Independent optional inventory and explicit bounded export; qualification only.
/// Delivery callback runs within the same consent reservation as protected readback.</summary>
public interface IObservatoryDiagnosticAccess
{
    Task<bool> InventoryAsync(ProjectId project, string invocationId, long revision,
        Func<DiagnosticInventory, CancellationToken, Task<bool>> deliver, CancellationToken cancellation);

    Task<bool> ExportMetadataAsync(ProjectId project, string invocationId, long revision, string confirmation,
        Func<DiagnosticInventory, CancellationToken, Task<bool>> deliver, CancellationToken cancellation);

    Task<bool> ExportCaptureAsync(ProjectId project, string invocationId, string captureId, long revision, string confirmation,
        Func<ProtectedCaptureDetail, CancellationToken, Task<bool>> deliver, CancellationToken cancellation);
}
