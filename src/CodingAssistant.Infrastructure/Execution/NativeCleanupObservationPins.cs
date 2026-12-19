using System.Collections.ObjectModel;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Owner-configured read-only observer closure, separate from frozen historical qualification.
/// No active recovery bridge or generated dispatch entrypoint can be selected through this type.</summary>
internal sealed class NativeCleanupObservationPins
{
    internal const string AdapterPath = "tools/m4/native_exact_cleanup.mjs";
    internal static IReadOnlyList<string> RequiredFiles { get; } = Array.AsReadOnly(
        EvaluationBinderPins.PilotFiles.Concat([NativeCleanupObservationRequest.ScriptPath, AdapterPath]).ToArray());

    private readonly string _root;
    private readonly IReadOnlyDictionary<string, string> _modulePins;

    private NativeCleanupObservationPins(string root, string node, string nodeHash, string docker, string dockerHash,
        IReadOnlyDictionary<string, string> modulePins)
    {
        _root = root;
        NodeExecutable = node;
        NodeSha256 = nodeHash;
        DockerExecutable = docker;
        DockerSha256 = dockerHash;
        _modulePins = modulePins;
        BindingSha256 = CanonicalJson.Hash(new
        {
            schemaVersion = 1,
            kind = "read-only-native-cleanup-observer-pins",
            root,
            node,
            nodeHash,
            docker,
            dockerHash,
            modulePins,
        }).Value;
    }

    internal string NodeExecutable { get; }
    internal string NodeSha256 { get; }
    internal string DockerExecutable { get; }
    internal string DockerSha256 { get; }
    internal string Script => Path.Combine(_root, NativeCleanupObservationRequest.ScriptPath);
    internal string ActiveRecoveryScript => Path.Combine(_root, NativeActiveCleanupRequest.ScriptPath);
    internal string BindingSha256 { get; }

    internal static NativeCleanupObservationPins Prepare(string root, string node, string nodeHash,
        string docker, string dockerHash, IReadOnlyDictionary<string, string> modulePins)
    {
        if (!Path.IsPathFullyQualified(root))
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceRequired);
        }

        var snapshot = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(modulePins, StringComparer.Ordinal));
        var pins = new NativeCleanupObservationPins(Path.GetFullPath(root), EvaluationBinderPins.RequireFile(node, nodeHash),
            nodeHash, EvaluationBinderPins.RequireFile(docker, dockerHash), dockerHash, snapshot);
        pins.VerifyFiles();
        return pins;
    }

    internal void VerifyFiles()
    {
        if (_modulePins.Count != RequiredFiles.Count ||
            !_modulePins.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(RequiredFiles))
        {
            throw new DomainException(ErrorCode.PilotHostFilePinsRequired);
        }

        foreach (var relative in RequiredFiles)
        {
            EvaluationBinderPins.RequireFile(Path.Combine(_root, relative), _modulePins[relative]);
        }

        var node = EvaluationBinderPins.RequireFile(NodeExecutable, NodeSha256);
        var docker = EvaluationBinderPins.RequireFile(DockerExecutable, DockerSha256);
        if (!string.Equals(Path.GetFileName(node), "node.exe", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(docker), "docker.exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }
    }
}
