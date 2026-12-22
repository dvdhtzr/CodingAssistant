using CodingAssistant.Domain.Knowledge;

namespace CodingAssistant.Application.Knowledge;

/// <summary>What the architect was shown and which accepted reply used it.</summary>
public sealed record KnowledgeProposalEvidence(IReadOnlyList<KnowledgeSourceSelection> Selection,
    KnowledgeSearchResult Search, string ContextSha256, string ArchitectReference, string ArchitectModel,
    string ArchitectModelDigest, string ArchitectLeaseId, string ArchitectResponseSha256);
