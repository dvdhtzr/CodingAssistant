using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Structurally validated read-only metadata, not attestation or durable cleanup confirmation.
/// The legacy wire field archiveSha256 hashes the archived journal, not the generated source archive.</summary>
internal sealed record NativeCleanupObservation(string IdentitySha256, string ContainerId, string JournalSha256,
    string ObservationSha256, string ResponseJson)
{
    internal bool ExecutionEnabled => false;
    internal bool CleanupConfirmed => false;
}

/// <summary>Fixed read-only bridge request bound to one exact durable recovery identity.
/// No container ID, command, source, recovery mutation or executable is supplied by the caller.</summary>
internal sealed class NativeCleanupObservationRequest
{
    internal const int ByteLimit = 4096;
    internal const string ScriptPath = "tools/m4/native_cleanup_observation_bridge.mjs";
    private static readonly Regex EnginePattern = new(@"\A[A-Za-z0-9:_-]{1,128}\z", RegexOptions.CultureInvariant);
    private static readonly string[] Fields =
    [
        "schemaVersion", "status", "attemptId", "engineId", "policySha256", "containerId", "archiveSha256",
        "containerRemoved", "executionEnabled", "runtimeQualified", "generatedArtifactVerified",
    ];

    private readonly string _attemptId;
    private readonly string _engineId;
    private readonly string _policySha256;

    private NativeCleanupObservationRequest(NativeDispatchObligation obligation, string payload)
    {
        IdentitySha256 = obligation.IdentitySha256;
        JobName = obligation.JobName;
        _attemptId = obligation.AttemptId;
        _engineId = obligation.EngineId;
        _policySha256 = obligation.PolicySha256;
        Payload = payload;
        PayloadSha256 = Sha256Hex.Of(payload).Value;
    }

    internal string AttemptId => _attemptId;
    internal string IdentitySha256 { get; }
    internal string JobName { get; }
    internal string Payload { get; }
    internal string PayloadSha256 { get; }

    internal static NativeCleanupObservationRequest Create(NativeDispatchObligation obligation)
    {
        obligation.RequireIntact();
        if (!EnginePattern.IsMatch(obligation.EngineId))
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        var payload = JsonSerializer.Serialize(new
        {
            operation = "inspect-exact-cleanup",
            identity = new
            {
                attemptId = obligation.AttemptId,
                engineId = obligation.EngineId,
                policySha256 = obligation.PolicySha256,
                imageId = obligation.ImageId,
                candidateSha256 = obligation.CandidateSha256,
                archiveSha256 = obligation.ArchiveSha256,
            },
        });
        if (Encoding.UTF8.GetByteCount(payload) > ByteLimit)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        return new NativeCleanupObservationRequest(obligation, payload);
    }

    internal void RequireSame(NativeCleanupObservationRequest current)
    {
        if (IdentitySha256 != current.IdentitySha256 || JobName != current.JobName ||
            PayloadSha256 != current.PayloadSha256 || Payload != current.Payload)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }
    }

    internal NativeCleanupObservation Validate(string? raw)
    {
        if (raw is null || raw.Length < 2 || Encoding.UTF8.GetByteCount(raw) > ByteLimit)
        {
            throw new DomainException(ErrorCode.PilotNativeCleanupResponseInvalid);
        }

        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 4 });
            var value = document.RootElement;
            if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != Fields.Length ||
                !value.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(Fields) ||
                value.GetProperty("schemaVersion").GetInt32() != 1 ||
                value.GetProperty("status").GetString() != "PILOT_EXACT_CLEANUP_OBSERVED" ||
                value.GetProperty("attemptId").GetString() != _attemptId ||
                value.GetProperty("engineId").GetString() != _engineId ||
                value.GetProperty("policySha256").GetString() != _policySha256 ||
                value.GetProperty("containerRemoved").ValueKind != JsonValueKind.True ||
                new[] { "executionEnabled", "runtimeQualified", "generatedArtifactVerified" }
                    .Any(key => value.GetProperty(key).ValueKind != JsonValueKind.False))
            {
                throw new DomainException(ErrorCode.PilotNativeCleanupResponseInvalid);
            }

            var container = value.GetProperty("containerId").GetString();
            var journal = value.GetProperty("archiveSha256").GetString();
            if (!Sha256Hex.IsValid(container) || !Sha256Hex.IsValid(journal))
            {
                throw new DomainException(ErrorCode.PilotNativeCleanupResponseInvalid);
            }

            var exact = value.GetRawText();
            return new NativeCleanupObservation(IdentitySha256, container!, journal!, Sha256Hex.Of(exact).Value, exact);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new DomainException(ErrorCode.PilotNativeCleanupResponseInvalid);
        }
    }
}
