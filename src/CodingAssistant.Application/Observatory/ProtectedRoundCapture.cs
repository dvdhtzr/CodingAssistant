using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Observatory;

namespace CodingAssistant.Application.Observatory;

/// <summary>Optional protected capture boundary. No production registration until G1 qualification.
/// Policy is obtained before transmission and must be rechecked at each durable admission.
/// Implementations must not retain the raw arguments after the awaited operation.</summary>
public interface IProtectedRoundCapture
{
    Task<RecordingPolicy?> BeginAsync(AgentCall call, string leaseId, CancellationToken cancellation);

    Task<bool> RecordAsync(AgentCall call, string leaseId, RecordingPolicy policy, string requestBody,
        string responseBody, string? answer, CancellationToken cancellation);

    // Separate admitted protocol path. Legacy-only implementations fail closed.
    Task<bool> RecordQualifiedAsync(AgentCall call, NativeEngineerScope scope, string leaseId, RecordingPolicy policy,
        QualifiedRoundContent content, CancellationToken cancellation) => Task.FromResult(false);

    Task<bool> RecordQualifiedConsultationAsync(AgentCall call, NativeEngineerScope scope, string leaseId, RecordingPolicy policy,
        int ordinal, AtlasInspection inspection, QualifiedNativeCall? nativeCall, string? legacyRequest, string result,
        CancellationToken cancellation) => Task.FromResult(false);

    Task<bool> RecordConsultationAsync(AgentCall call, string leaseId, RecordingPolicy policy, int ordinal,
        AtlasInspection inspection, string request, string result, CancellationToken cancellation);
}
