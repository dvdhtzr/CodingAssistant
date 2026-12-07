using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

// Supplied only by trusted owner-local configuration, never HTTP or a model.
// The historical 43-file closure is unchanged; the bridge is separately pinned.
internal sealed record PilotInspectorPins(string RepositoryRoot, string NodeExecutable, string NodeSha256,
    string DockerExecutable, string DockerSha256, string InspectorSha256, string BridgeSha256,
    IReadOnlyDictionary<string, string> ModulePins);

internal sealed record PilotHistoricalInspection(string JobIoEvidenceSha256, string BindingSha256,
    JsonElement Summary)
{
    internal bool ExecutionEnabled => false;
    internal bool RuntimeQualified => false;
}

/// <summary>
/// Read-only preparation and completion boundary for the existing pinned historical inspector.
/// The result is not runtime attestation, an execution grant or a reviewed evaluation contract.
/// </summary>
internal sealed class PilotInspectorBinding
{
    internal const string InspectorPath = "tools/m4/static_web_pilot_evidence.mjs";
    internal const string BridgePath = "tools/m4/windows_job_fixed_io.mjs";
    private static readonly Regex ReceiptName = new(@"^windows-static-web-[0-9a-f]{12}\.json\z",
        RegexOptions.CultureInvariant);
    private static readonly HashSet<string> JobOnly = new(StringComparer.Ordinal)
    {
        "tools/m4/static_web_candidate_payload.mjs",
        "tools/m4/static_web_candidate_transport.mjs",
        "tools/m4/static_web_candidate_transport_bridge.mjs",
        "tools/m4/static_web_candidate_dispatch.mjs",
        "tools/m4/windows_job_recovery_control.mjs",
    };

    private readonly PilotInspectorPins _pins;
    private readonly string[] _receipts;

    private PilotInspectorBinding(PilotInspectorPins pins, string[] receipts)
    {
        _pins = pins;
        _receipts = receipts;
        Payload = JsonSerializer.Serialize(new
        {
            operation = "inspect-complete-pilot",
            receiptNames = receipts,
        });
    }

    internal string Payload { get; }
    internal string PinBindingSha256 => CanonicalJson.Hash(new { Pins = _pins, ReceiptNames = _receipts }).Value;
    internal IReadOnlyList<string> ReceiptNames => Array.AsReadOnly(_receipts);
    internal string TransportScript => Path.Combine(_pins.RepositoryRoot, PilotTransportRequest.ScriptPath);
    internal string NodeExecutable => _pins.NodeExecutable;
    internal string DockerExecutable => _pins.DockerExecutable;
    internal string NodeSha256 => _pins.NodeSha256;
    internal string DockerSha256 => _pins.DockerSha256;
    internal string Script => Path.Combine(_pins.RepositoryRoot, InspectorPath);

    internal static PilotInspectorBinding Prepare(PilotInspectorPins pins, IReadOnlyList<string> receipts)
    {
        var selection = receipts.ToArray();
        if (selection.Length != 10 || selection.Distinct(StringComparer.Ordinal).Count() != 10 ||
            selection.Any(name => name is null || !ReceiptName.IsMatch(name)))
        {
            throw new DomainException(ErrorCode.PilotReceiptSelectionInvalid);
        }

        // Snapshot before verifying so an externally mutable dictionary cannot alter a prepared request.
        if (!Path.IsPathFullyQualified(pins.RepositoryRoot))
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceRequired);
        }

        var snapshot = pins with
        {
            RepositoryRoot = Path.GetFullPath(pins.RepositoryRoot),
            NodeExecutable = EvaluationBinderPins.RequireFile(pins.NodeExecutable, pins.NodeSha256),
            DockerExecutable = EvaluationBinderPins.RequireFile(pins.DockerExecutable, pins.DockerSha256),
            ModulePins = new ReadOnlyDictionary<string, string>(
                new Dictionary<string, string>(pins.ModulePins, StringComparer.Ordinal)),
        };
        var prepared = new PilotInspectorBinding(snapshot, selection);
        prepared.VerifyFiles();
        return prepared;
    }

    internal void VerifyFiles()
    {
        EvaluationBinderPins.RequireClosure(_pins.RepositoryRoot, _pins.ModulePins, EvaluationBinderPins.PilotFiles);
        EvaluationBinderPins.RequireFile(Script, _pins.InspectorSha256);
        EvaluationBinderPins.RequireFile(Path.Combine(_pins.RepositoryRoot, BridgePath), _pins.BridgeSha256);
        var node = EvaluationBinderPins.RequireFile(_pins.NodeExecutable, _pins.NodeSha256);
        var docker = EvaluationBinderPins.RequireFile(_pins.DockerExecutable, _pins.DockerSha256);
        if (!string.Equals(Path.GetFileName(node), "node.exe", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(docker), "docker.exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }
    }

    internal PilotHistoricalInspection Complete(string raw)
    {
        if (raw.Length is < 2 or > 90000)
        {
            throw new DomainException(ErrorCode.PilotHostResponseInvalid);
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var summary = document.RootElement;
            PilotQualificationEvidence.Validate(summary);

            var dispatch = summary.GetProperty("dispatchQualification");
            var job = summary.GetProperty("jobQualification");
            var io = summary.GetProperty("jobIoQualification");
            if (dispatch.GetProperty("nodeSha256").GetString() != _pins.NodeSha256 ||
                dispatch.GetProperty("dockerSha256").GetString() != _pins.DockerSha256 ||
                dispatch.GetProperty("moduleClosureSha256").GetString() != LegacyModuleDigest(false))
            {
                throw new DomainException(ErrorCode.PilotDispatchBindingChanged);
            }

            if (job.GetProperty("modulePinsSha256").GetString() != LegacyModuleDigest(true) ||
                io.GetProperty("bridgeSha256").GetString() != _pins.BridgeSha256)
            {
                throw new DomainException(ErrorCode.PilotJobIoBindingChanged);
            }

            // Verify all trusted files again after inspection. This narrows races but is not
            // protection against concurrent modification and restoration by the same host account.
            VerifyFiles();
            var historical = summary.GetProperty("jobIoEvidenceSha256").GetString()!;
            var binding = CanonicalJson.Hash(new
            {
                schemaVersion = 1,
                kind = "historical-inspection-only",
                receiptNames = _receipts,
                _pins.NodeSha256,
                _pins.DockerSha256,
                _pins.InspectorSha256,
                _pins.BridgeSha256,
                _pins.ModulePins,
                jobIoEvidenceSha256 = historical,
                wireSummarySha256 = Sha256Hex.Of(summary.GetRawText()).Value,
            }).Value;
            return new PilotHistoricalInspection(historical, binding, summary.Clone());
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.PilotHostResponseInvalid);
        }
    }

    private string LegacyModuleDigest(bool includeJobModules)
    {
        // dispatchClosure() hashes the original 38 paths in ordinal order.
        // currentJobModulePins() adds five paths; the job receipt hash sorts the entire map.
        // These are legacy JSON.stringify wire digests over fixed ASCII names and lowercase hex,
        // not newly defined v2 canonical binding hashes.
        var selected = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, hash) in _pins.ModulePins)
        {
            if (includeJobModules || !JobOnly.Contains(name))
            {
                selected.Add(name, hash);
            }
        }

        return Sha256Hex.Of(JsonSerializer.Serialize(selected)).Value;
    }
}
