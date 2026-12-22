namespace CodingAssistant.Application.Review;

/// <summary>Names the exact committed decision and classified proposal; no ownerAuthorized shortcut.</summary>
public sealed record DelegatedRepairRequest(string? GrantId, string? GrantSha256, string? DecisionId, string? ProposalId,
    string? ProposalSha256, string? TriageSha256, int TriageRevision, IReadOnlyList<string>? Paths, bool Lineage = false);
