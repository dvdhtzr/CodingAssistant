using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

/// <summary>Selection reconstructed by a future host binder, never from an HTTP request or model.</summary>
public sealed record PilotTransportSelection(string AttemptId, string AdmissionSha256, string CandidateSha256,
    string ArchiveSha256, string CompleteEvidenceSha256, string PolicySha256, string AdapterSha256,
    string EvaluatorSha256, string EngineId, string SourceFingerprint, int AssetCount)
{
    internal bool Valid => HexId.IsValid(AttemptId) && EngineId is { Length: > 0 and <= 200 } &&
        !EngineId.Any(char.IsControl) && AssetCount is > 0 and <= 100 &&
        new[] { AdmissionSha256, CandidateSha256, ArchiveSha256, CompleteEvidenceSha256, PolicySha256,
            AdapterSha256, EvaluatorSha256, SourceFingerprint }.All(Sha256Hex.IsValid);
}

/// <summary>Bounded metadata only. A valid preview is not a native launch descriptor or a proof of host provenance.</summary>
public sealed class PilotTransportPreview
{
    private static readonly string[] Fields =
    [
        "schemaVersion", "status", "attemptId", "candidateSha256", "archiveSha256", "evaluatorSha256",
        "adapterSha256", "policySha256", "admissionSha256", "completeEvidenceSha256", "engineId", "sourceFingerprint",
        "assetCount", "payloadSha256", "transportSha256", "transportBytes", "executionEnabled", "runtimeQualified", "generatedArtifactVerified",
    ];

    private PilotTransportPreview(PilotTransportSelection selection, string transportSha256, string descriptorJson)
    {
        Selection = selection;
        TransportSha256 = transportSha256;
        DescriptorJson = descriptorJson;
        DescriptorSha256 = Sha256Hex.Of(descriptorJson).Value;
    }

    public PilotTransportSelection Selection { get; }

    public string TransportSha256 { get; }

    public string DescriptorSha256 { get; }

    public string DescriptorJson { get; }

    public static PilotTransportPreview Validate(string? raw, PilotTransportSelection selection)
    {
        if (raw is null || raw.Length is < 2 or > 16000 || !selection.Valid)
        {
            throw new DomainException(ErrorCode.PilotTransportResponseInvalid);
        }

        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 8 });
            var value = document.RootElement;
            if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != Fields.Length ||
                !value.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(Fields) ||
                value.GetProperty("schemaVersion").GetInt32() != 1 ||
                value.GetProperty("status").GetString() != "CANDIDATE_TRANSPORT_PREPARED_ONLY" ||
                value.GetProperty("attemptId").GetString() != selection.AttemptId ||
                value.GetProperty("admissionSha256").GetString() != selection.AdmissionSha256 ||
                value.GetProperty("candidateSha256").GetString() != selection.CandidateSha256 ||
                value.GetProperty("archiveSha256").GetString() != selection.ArchiveSha256 ||
                value.GetProperty("completeEvidenceSha256").GetString() != selection.CompleteEvidenceSha256 ||
                value.GetProperty("policySha256").GetString() != selection.PolicySha256 ||
                value.GetProperty("adapterSha256").GetString() != selection.AdapterSha256 ||
                value.GetProperty("evaluatorSha256").GetString() != selection.EvaluatorSha256 ||
                value.GetProperty("engineId").GetString() != selection.EngineId ||
                value.GetProperty("sourceFingerprint").GetString() != selection.SourceFingerprint ||
                value.GetProperty("assetCount").GetInt32() != selection.AssetCount ||
                value.GetProperty("transportBytes").GetInt32() is < 1 or > 4194304 ||
                !Sha256Hex.IsValid(value.GetProperty("payloadSha256").GetString()) ||
                !Sha256Hex.IsValid(value.GetProperty("transportSha256").GetString()) ||
                new[] { "executionEnabled", "runtimeQualified", "generatedArtifactVerified" }
                    .Any(key => value.GetProperty(key).ValueKind != JsonValueKind.False))
            {
                throw new DomainException(ErrorCode.PilotTransportResponseInvalid);
            }

            // Preserve v1 exact transport descriptor byte identity.
            return new PilotTransportPreview(selection, value.GetProperty("transportSha256").GetString()!,
                value.GetRawText());
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new DomainException(ErrorCode.PilotTransportResponseInvalid);
        }
    }
}
