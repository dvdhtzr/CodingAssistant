using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

/// <summary>Host-owned work binding; permission to retrieve never permits work admission, writes or tools.</summary>
public sealed record RoleKnowledgeScope(AgentRole Role, KnowledgePurpose Purpose, string WorkSha256,
    string Model, string ModelDigest)
{
    public void Require()
    {
        if (KnowledgeCuration.Role(Purpose) != Role)
        {
            throw new DomainException(ErrorCode.AgentCapabilityDenied);
        }

        _ = Sha256Hex.Parse(WorkSha256);
        _ = ModelName.Require(Model);
        _ = Sha256Hex.Parse(ModelDigest);
    }

    public int MaximumResults => Purpose is KnowledgePurpose.Requirements or KnowledgePurpose.IndependentLeadReview or
        KnowledgePurpose.IndependentQaReview ? 2 : 4;

    public int CharacterBudget => MaximumResults == 2 ? 2400 : 4800;
}

/// <summary>Internal role-specific corpus read; not an HTTP or model-selected capability.</summary>
public interface IRoleKnowledgeRetrievalStore
{
    Task<IReadOnlyList<KnowledgeSourceVersion>> ReadRoleSelectedAsync(ProjectId projectId,
        RoleKnowledgeScope scope, IReadOnlyList<KnowledgeSourceSelection> selection, CancellationToken cancellation);
}
