using System.Text;
using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Cleanup-only command, derived exclusively from the exact terminal observation request.
/// Its outcome is deliberately a different type from an independent cleanup observation.</summary>
internal sealed class NativeActiveCleanupRequest
{
    internal const string ScriptPath = "tools/m4/native_active_recovery_bridge.mjs";
    private readonly NativeCleanupObservationRequest _observationRequest;

    private NativeActiveCleanupRequest(NativeCleanupObservationRequest observationRequest, string payload)
    {
        _observationRequest = observationRequest;
        Payload = payload;
    }

    internal string Payload { get; }
    internal NativeCleanupObservationRequest ObservationRequest => _observationRequest;
    internal string JobName => @"Local\CodingAssistant-PilotRecovery-" + HexId.Require(_observationRequest.AttemptId);

    internal static NativeActiveCleanupRequest Create(NativeCleanupObservationRequest request)
    {
        using var source = JsonDocument.Parse(request.Payload);
        var payload = JsonSerializer.Serialize(new
        {
            operation = "recover-exact-cleanup",
            identity = source.RootElement.GetProperty("identity"),
        });
        if (Encoding.UTF8.GetByteCount(payload) > NativeCleanupObservationRequest.ByteLimit)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        return new NativeActiveCleanupRequest(request, payload);
    }

    internal NativeActiveCleanupOutcome Validate(string raw)
    {
        // Legacy active bridge returns the same wire shape. Never return that observation
        // object or its raw bytes to the confirmation writer.
        var parsed = _observationRequest.Validate(raw);
        return new NativeActiveCleanupOutcome(parsed.IdentitySha256, parsed.ContainerId, parsed.JournalSha256);
    }
}

internal sealed record NativeActiveCleanupOutcome(string IdentitySha256, string ContainerId, string JournalSha256)
{
    internal void RequireIndependentAgreement(NativeCleanupObservation observation)
    {
        if (IdentitySha256 != observation.IdentitySha256 || ContainerId != observation.ContainerId ||
            JournalSha256 != observation.JournalSha256)
        {
            throw new DomainException(ErrorCode.PilotNativeCleanupResponseInvalid);
        }
    }
}
