using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Planning;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

public sealed record KnowledgeArchitectureRequest(int SpecificationVersion, string SpecificationSha256,
    string Topic, int ExpectedRevision, string Query, IReadOnlyList<KnowledgeSourceSelection> Sources,
    string? Confirmation);

public sealed record KnowledgeArchitecturePreview(string Confirmation, string ArchitectModel,
    string ArchitectModelDigest, KnowledgeSearchPreview Search);

public sealed record KnowledgeArchitectCall(SolutionArchitectRequest Request, string ModelDigest,
    string ContextSha256, string Query, IReadOnlyList<KnowledgeCitation> Citations, Func<CancellationToken, Task> RequireCurrent);

public sealed record KnowledgeArchitectReply(ArchitectureRecommendation Recommendation, AcceptedAgentReply Receipt);

public interface IKnowledgeArchitect
{
    Task<KnowledgeArchitectReply> RecommendAsync(KnowledgeArchitectCall call, CancellationToken cancellation);
}

public sealed record KnowledgeProposalEvidence(IReadOnlyList<KnowledgeSourceSelection> Selection,
    KnowledgeSearchResult Search, string ContextSha256, string ArchitectReference, string ArchitectModel,
    string ArchitectModelDigest, string ArchitectLeaseId, string ArchitectResponseSha256);
