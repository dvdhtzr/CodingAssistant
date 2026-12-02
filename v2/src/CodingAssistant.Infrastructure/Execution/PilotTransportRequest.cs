using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Read-only request for the existing pinned preview bridge. No executable bytes, command selection,
/// native launch, or permission to dispatch are returned. The host must recapture after preview.</summary>
internal sealed class PilotTransportRequest
{
    internal const string ScriptPath = "tools/m4/static_web_candidate_transport_bridge.mjs";
    internal const int RequestByteLimit = 3 * 1024 * 1024 - 1;
    internal const int ResponseByteLimit = 16000;
    internal const int ErrorByteLimit = 8192;
    private static readonly Regex ReceiptName = new(@"^windows-static-web-[0-9a-f]{12}\.json\z",
        RegexOptions.CultureInvariant);

    private readonly PilotInspectorBinding _pins;
    private readonly NativeTransportSnapshot _capture;

    private PilotTransportRequest(PilotInspectorBinding pins, PilotHistoricalInspection history, NativeTransportSnapshot capture,
        PilotTransportSelection selection, string payload)
    {
        _pins = pins;
        _capture = capture;
        Selection = selection;
        Payload = payload;
        PayloadSha256 = Sha256Hex.Of(payload).Value;
        HistoricalBindingSha256 = history.BindingSha256;
        HistoricalEvidenceSha256 = history.JobIoEvidenceSha256;
    }

    internal string Payload { get; }
    internal string PayloadSha256 { get; }
    internal string HistoricalBindingSha256 { get; }
    internal string HistoricalEvidenceSha256 { get; }
    internal PilotTransportSelection Selection { get; }
    internal string Script => _pins.TransportScript;
    internal string NodeExecutable => _pins.NodeExecutable;
    internal string NodeSha256 => _pins.NodeSha256;
    internal string DockerExecutable => _pins.DockerExecutable;
    internal string DockerSha256 => _pins.DockerSha256;

    internal static PilotTransportRequest Prepare(PilotInspectorBinding pins, PilotHistoricalInspection inspected,
        NativeTransportSnapshot capture, string trustedReceiptName, string attemptId)
    {
        if (trustedReceiptName is null || !ReceiptName.IsMatch(trustedReceiptName) ||
            pins.ReceiptNames.Count != 10 || pins.ReceiptNames.Contains(trustedReceiptName, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.PilotReceiptSelectionInvalid);
        }

        var history = RequireInspection(pins, inspected);
        var identity = capture.Identity;
        identity.RequireValid();
        _ = HexId.Require(capture.ProposalId);
        if (!Sha256Hex.IsValid(capture.AuthorizationSha256) || capture.AssetCount is < 1 or > 100)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        var summary = history.Summary;
        PilotHistoricalAttempts.RequireFresh(summary, attemptId);
        var build = summary.GetProperty("buildQualification");
        var policy = build.GetProperty("policy");
        var selection = new PilotTransportSelection(attemptId, identity.AdmissionSha256, identity.CandidateSha256,
            identity.ArchiveSha256, summary.GetProperty("dispatchEvidenceSha256").GetString()!,
            build.GetProperty("policySha256").GetString()!, policy.GetProperty("adapterSha256").GetString()!,
            identity.EvaluatorSha256, summary.GetProperty("engineId").GetString()!, identity.SourceFingerprint, capture.AssetCount);
        var payload = Serialize(capture, policy, selection, trustedReceiptName, pins.ReceiptNames);
        return new PilotTransportRequest(pins, history, capture, selection, payload);
    }

    internal void VerifyFiles() => _pins.VerifyFiles();

    internal PilotTransportPreview Complete(string raw, NativeTransportSnapshot current, PilotHistoricalInspection inspected)
    {
        var history = RequireInspection(_pins, inspected);
        if (current != _capture || history.BindingSha256 != HistoricalBindingSha256 ||
            history.JobIoEvidenceSha256 != HistoricalEvidenceSha256)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        if (raw is null || Encoding.UTF8.GetByteCount(raw) > ResponseByteLimit)
        {
            throw new DomainException(ErrorCode.PilotTransportResponseInvalid);
        }

        return PilotTransportPreview.Validate(raw, Selection);
    }

    private static PilotHistoricalInspection RequireInspection(PilotInspectorBinding pins, PilotHistoricalInspection inspected)
    {
        // Recompute from the exact summary bytes and pinned receipt order; never trust an asserted digest.
        var current = pins.Complete(inspected.Summary.GetRawText());
        if (current.BindingSha256 != inspected.BindingSha256 || current.JobIoEvidenceSha256 != inspected.JobIoEvidenceSha256)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        return current;
    }

    private static string Serialize(NativeTransportSnapshot capture, JsonElement policy, PilotTransportSelection selection,
        string trustedReceiptName, IReadOnlyList<string> receipts)
    {
        try
        {
            if (capture.ArchiveBase64.Length is < 1 or > 2800000 || capture.ScopeJson.Length > 90000 ||
                capture.CriteriaJson.Length > 300000 || capture.ContractJson.Length > 300000 ||
                capture.QualificationJson.Length > 16000)
            {
                throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
            }

            var bytes = Convert.FromBase64String(capture.ArchiveBase64);
            if (bytes.Length is < 1 or > 2 * 1024 * 1024 ||
                Convert.ToBase64String(bytes) != capture.ArchiveBase64 ||
                Sha256Hex.Of(bytes).Value != capture.Identity.ArchiveSha256)
            {
                throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
            }

            using var scope = JsonDocument.Parse(capture.ScopeJson);
            using var criteria = JsonDocument.Parse(capture.CriteriaJson);
            using var contract = JsonDocument.Parse(capture.ContractJson);
            using var qualification = JsonDocument.Parse(capture.QualificationJson);
            RequireScope(capture, scope.RootElement);
            RequirePolicy(capture, policy, qualification.RootElement);
            if (criteria.RootElement.ValueKind != JsonValueKind.Array || criteria.RootElement.GetArrayLength() is < 1 or > 64 ||
                contract.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
            }

            var payload = JsonSerializer.Serialize(new
            {
                operation = "prepare-candidate-transport",
                trustedReceiptName,
                receiptNames = receipts.Take(7).ToArray(),
                currentScope = scope.RootElement,
                criteria = criteria.RootElement,
                reviewedContract = contract.RootElement,
                archiveBase64 = capture.ArchiveBase64,
                selection = new
                {
                    attemptId = selection.AttemptId,
                    admissionSha256 = selection.AdmissionSha256,
                    candidateSha256 = selection.CandidateSha256,
                    archiveSha256 = selection.ArchiveSha256,
                    completeEvidenceSha256 = selection.CompleteEvidenceSha256,
                    policySha256 = selection.PolicySha256,
                    adapterSha256 = selection.AdapterSha256,
                },
            });
            if (Encoding.UTF8.GetByteCount(payload) > RequestByteLimit)
            {
                throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
            }

            return payload;
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }
    }

    private static void RequireScope(NativeTransportSnapshot capture, JsonElement scope)
    {
        var identity = capture.Identity;
        if (scope.GetProperty("taskId").GetString() != identity.ProjectId ||
            scope.GetProperty("engineeringRunId").GetString() != identity.RunId ||
            scope.GetProperty("planSha256").GetString() != identity.PlanSha256 ||
            scope.GetProperty("specificationSha256").GetString() != identity.SpecificationSha256 ||
            scope.GetProperty("architectureSha256").GetString() != identity.ArchitectureSha256 ||
            scope.GetProperty("model").GetString() != identity.Model ||
            scope.GetProperty("sourceFingerprint").GetString() != identity.SourceFingerprint ||
            scope.GetProperty("scopeSha256").GetString() != identity.ScopeSha256 ||
            scope.GetProperty("lineageSha256").GetString() != identity.LineageSha256 ||
            scope.GetProperty("status").GetString() != "SCOPE_CANDIDATE" ||
            scope.GetProperty("executionEnabled").ValueKind != JsonValueKind.False ||
            scope.GetProperty("files").GetArrayLength() != capture.AssetCount)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }
    }

    private static void RequirePolicy(NativeTransportSnapshot capture, JsonElement policy, JsonElement qualification)
    {
        if (policy.GetProperty("evaluatorSha256").GetString() != capture.Identity.EvaluatorSha256 ||
            qualification.GetProperty("evaluatorSha256").GetString() != capture.Identity.EvaluatorSha256 ||
            new[] { "imageId", "registryDigest", "seccompSha256" }.Any(key =>
                policy.GetProperty(key).GetString() != qualification.GetProperty(key).GetString()) ||
            policy.GetProperty("pidLimit").GetInt32() != qualification.GetProperty("fixturePidLimit").GetInt32())
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }
    }
}
