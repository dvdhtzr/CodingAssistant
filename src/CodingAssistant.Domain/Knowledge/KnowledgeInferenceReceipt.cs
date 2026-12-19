using System.Text;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

/// <summary>Auxiliary context identity carried in the atomic accepted inference event.
/// The original work reference and source fingerprint remain the lease's canonical identity.
/// No source, query, prompt or response text is retained here.</summary>
public sealed record KnowledgeInferenceReceipt(AgentRole Role, string ReferenceId, string SourceSha256,
    string ContextSha256, string ModelDigest)
{
    public string Payload()
    {
        _ = Sha256Hex.Parse(SourceSha256);
        _ = Sha256Hex.Parse(ContextSha256);
        _ = Sha256Hex.Parse(ModelDigest);
        if (!Enum.IsDefined(Role) || string.IsNullOrWhiteSpace(ReferenceId) || ReferenceId.Length > 200)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return Encoding.UTF8.GetString(CanonicalJson.Serialize(new
        {
            protocol = "codingassistant-knowledge-inference-receipt-v1",
            Role,
            ReferenceId,
            SourceSha256,
            ContextSha256,
            ModelDigest,
        }));
    }

    public void RequireLease(InferenceLease lease, ResponseObservation observation)
    {
        _ = Payload();
        if (lease.State != InferenceLeaseState.Active || lease.Role != Role || lease.ReferenceId != ReferenceId ||
            lease.SourceSha256 != SourceSha256 || observation.DigestBefore != ModelDigest ||
            observation.DigestAfter != ModelDigest || !Sha256Hex.IsValid(observation.ResponseSha256))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }
}
