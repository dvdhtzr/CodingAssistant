using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

/// <summary>Exact owner-approved qualification for one installed model and protocol combination.
/// Not model-generated, not a permission to execute source, and never inferred from a tag alone.</summary>
public sealed record EngineerProtocolQualification(string Model, string ModelDigest, string ServerVersion,
    bool Streaming, bool NativeAtlas, int ContractRevision, string EvidenceSha256)
{
    public const int CurrentContractRevision = 1;

    public void Validate()
    {
        if (!ModelName.IsValidLocal(Model) || !Sha256Hex.IsValid(ModelDigest) || !IsVersion(ServerVersion) ||
            (!Streaming && !NativeAtlas) || ContractRevision != CurrentContractRevision ||
            !Sha256Hex.IsValid(EvidenceSha256))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }

    public static bool IsVersion(string? version) => version is { Length: >= 1 and <= 64 } &&
        version[0] is >= '0' and <= '9' &&
        version.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or '.' or '-' or '+');
}
