using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

// Owner-local configuration only. The pin set must be supplied explicitly; never accepted over HTTP.
internal sealed record NativeEvaluationBinderPins(string RepositoryRoot, string NodeExecutable, string NodeSha256,
    string DockerExecutable, string DockerSha256, IReadOnlyDictionary<string, string> ModulePins,
    string ReceiptName, string ReceiptSha256);

internal sealed class NativeEvaluationBinderRequest
{
    private const string BridgePath = "tools/m4/static_web_evaluation_host_bridge.mjs";
    private static readonly Regex ReceiptPattern = new(@"\Awindows-static-web-[0-9a-f]{12}\.json\z", RegexOptions.CultureInvariant);
    private readonly NativeEvaluationBinderPins _pins;
    private readonly string _receiptFile;

    private NativeEvaluationBinderRequest(NativeEvaluationBinderPins pins, NativeEvaluationPlanningInput input, string receiptFile)
    {
        _pins = pins;
        _receiptFile = receiptFile;
        Input = input;
    }

    internal NativeEvaluationPlanningInput Input { get; }
    internal string NodeExecutable => _pins.NodeExecutable;
    internal string NodeSha256 => _pins.NodeSha256;
    internal string DockerExecutable => _pins.DockerExecutable;
    internal string DockerSha256 => _pins.DockerSha256;
    internal string Script => Path.Combine(_pins.RepositoryRoot, BridgePath);
    internal string Payload => Input.Payload;
    internal string ReceiptName => _pins.ReceiptName;
    internal string RepositoryRoot => _pins.RepositoryRoot;
    internal string PinBindingSha256 => CanonicalJson.Hash(_pins).Value;

    internal NativeActiveCleanupPins PrepareQualificationCleanupPins(IReadOnlyDictionary<string, string> additionalPins)
    {
        VerifyFiles();
        var required = NativeCleanupObservationPins.RequiredFiles.Except(EvaluationBinderPins.PilotFiles, StringComparer.Ordinal)
            .Append(NativeActiveCleanupRequest.ScriptPath).ToArray();
        var snapshot = new Dictionary<string, string>(additionalPins, StringComparer.Ordinal);
        if (snapshot.Count != required.Length || !snapshot.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(required))
        {
            throw new DomainException(ErrorCode.PilotHostFilePinsRequired);
        }

        var observerPins = new Dictionary<string, string>(_pins.ModulePins, StringComparer.Ordinal);
        foreach (var name in required.Where(name => name != NativeActiveCleanupRequest.ScriptPath))
        {
            observerPins.Add(name, snapshot[name]);
        }

        var observer = NativeCleanupObservationPins.Prepare(_pins.RepositoryRoot, NodeExecutable, NodeSha256,
            DockerExecutable, DockerSha256, observerPins);
        return NativeActiveCleanupPins.Prepare(observer, snapshot[NativeActiveCleanupRequest.ScriptPath]);
    }

    // Derive the pilot inspection from the immutable binder pin snapshot. No second root,
    // executable, module closure or trusted fixture selection may be substituted.
    internal PilotInspectorBinding PreparePilotInspector(string inspectorSha256, string bridgeSha256,
        IReadOnlyList<string> receiptNames)
    {
        VerifyFiles();
        var prepared = PilotInspectorBinding.Prepare(new PilotInspectorPins(_pins.RepositoryRoot,
            NodeExecutable, NodeSha256, DockerExecutable, DockerSha256, inspectorSha256, bridgeSha256,
            _pins.ModulePins), receiptNames);
        if (prepared.ReceiptNames.Contains(ReceiptName, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.PilotReceiptSelectionInvalid);
        }

        return prepared;
    }

    internal static NativeEvaluationBinderRequest Prepare(NativeEvaluationBinderPins pins, NativeEvaluationPlanningInput input) =>
        PrepareCore(pins, input, inspection: false);

    internal static NativeEvaluationBinderRequest PrepareInspection(NativeEvaluationBinderPins pins)
    {
        var payload = JsonSerializer.Serialize(new
        {
            operation = "inspect-receipt",
            receiptName = pins.ReceiptName,
        });
        return PrepareCore(pins, new NativeEvaluationPlanningInput(Sha256Hex.Of(payload).Value, payload), inspection: true);
    }

    private static NativeEvaluationBinderRequest PrepareCore(NativeEvaluationBinderPins pins,
        NativeEvaluationPlanningInput input, bool inspection)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        if (!Path.IsPathFullyQualified(pins.RepositoryRoot) || !ReceiptPattern.IsMatch(pins.ReceiptName) ||
            !Sha256Hex.IsValid(input.BindingSha256))
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(localAppData))
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }

        var snapshot = pins with
        {
            RepositoryRoot = Path.GetFullPath(pins.RepositoryRoot),
            NodeExecutable = EvaluationBinderPins.RequireFile(pins.NodeExecutable, pins.NodeSha256),
            DockerExecutable = EvaluationBinderPins.RequireFile(pins.DockerExecutable, pins.DockerSha256),
            ModulePins = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(pins.ModulePins, StringComparer.Ordinal)),
        };
        var request = new NativeEvaluationBinderRequest(snapshot, input, Path.Combine(localAppData,
            "CodingAssistant", "qualifications", pins.ReceiptName));
        request.VerifyFiles();
        _ = PilotPreviewIo.Encode(request.Payload);
        using var document = JsonDocument.Parse(request.Payload);
        var payload = document.RootElement;
        if (payload.ValueKind != JsonValueKind.Object || payload.EnumerateObject().Count() != (inspection ? 2 : 6) ||
            !payload.TryGetProperty("operation", out var operation) || operation.ValueKind != JsonValueKind.String ||
            operation.GetString() != (inspection ? "inspect-receipt" : "prepare-admission") ||
            !payload.TryGetProperty("receiptName", out var receipt) || receipt.ValueKind != JsonValueKind.String ||
            receipt.GetString() != pins.ReceiptName)
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }

        return request;
    }

    internal void VerifyFiles()
    {
        EvaluationBinderPins.RequireClosure(_pins.RepositoryRoot, _pins.ModulePins, EvaluationBinderPins.PilotFiles);
        var node = EvaluationBinderPins.RequireFile(NodeExecutable, NodeSha256);
        var docker = EvaluationBinderPins.RequireFile(DockerExecutable, DockerSha256);
        _ = EvaluationBinderPins.RequireFile(_receiptFile, _pins.ReceiptSha256);
        if (!string.Equals(Path.GetFileName(node), "node.exe", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(docker), "docker.exe", StringComparison.OrdinalIgnoreCase) ||
            new FileInfo(_receiptFile).Length is < 2 or > 65536)
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }
    }
}
