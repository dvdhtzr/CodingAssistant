using System.Text.Json;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Observatory;

// The qualification-only reader owns the current-policy delivery boundary. Callbacks
// must deliver synchronously with respect to the awaited operation, never cache content.
public interface IProtectedCaptureReader
{
    Task<RecordingPolicy> ReadPolicyAsync(ProjectId project, CancellationToken cancellation);

    Task<bool> ListAsync(ProjectId project, string invocationId, long revision,
        Func<ProtectedCaptureList, CancellationToken, Task<bool>> deliver, CancellationToken cancellation);

    Task<bool> ReadAsync(ProjectId project, string invocationId, string captureId, long revision,
        Func<ProtectedCaptureDetail, CancellationToken, Task<bool>> deliver, CancellationToken cancellation);
}

public sealed record ProtectedCaptureMetadata(string CaptureId, string InvocationId, int Round,
    int? ConsultationOrdinal, long PolicyRevision, string Level, string Classification,
    DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc, bool Redacted, bool Truncated, int PlaintextBytes)
{
    public static ProtectedCaptureMetadata From(CaptureIdentity identity) =>
        new(identity.CaptureId, identity.InvocationId, identity.Round, identity.ConsultationOrdinal,
            identity.PolicyRevision, identity.Level.ToString(), identity.Classification.ToString(),
            identity.CreatedUtc, identity.ExpiresUtc, identity.Redacted, identity.Truncated, identity.PlaintextBytes);
}

public sealed record ProtectedCaptureList(string ProjectId, string InvocationId, long PolicyRevision,
    IReadOnlyList<ProtectedCaptureMetadata> Captures, bool HasMore);

public sealed record ProtectedCaptureDetail(string ProjectId, ProtectedCaptureMetadata Capture, JsonElement Content);
