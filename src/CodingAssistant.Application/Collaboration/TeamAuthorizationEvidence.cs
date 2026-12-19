using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Collaboration;

public sealed record TeamPolicyEvidence(int Revision, string PolicySha256, string PlanSha256, string Status,
    IReadOnlyList<string> Operations, bool Current, DateTimeOffset? ApprovedUtc);

public sealed record TeamRepairAuthorizationReference(string Id, string Kind, string SessionId, string BindingSha256,
    int Revision, int MaxAdmissions, int ConsumedAdmissions, IReadOnlyList<string> Paths,
    bool AllowInScopeAdditionalConcerns, DateTimeOffset ApprovedUtc, DateTimeOffset? RevokedUtc);

/// <summary>Aggregate owner readback, never a new approval or an action-admission token.</summary>
public sealed record TeamAuthorizationEvidence(string ProjectId, string? ApprovedPlanSha256, TeamPolicyEvidence? Policy,
    CollaborationView? Session, IReadOnlyList<TeamRepairAuthorizationReference> Authorizations)
{
    public bool CombinedPlanAndRepairApproval => false;
    public bool SourceWriteAuthorized => false;
    public bool ExecutionEnabled => false;
    public bool Verified => false;
}

public interface ITeamAuthorizationEvidenceReader
{
    Task<TeamAuthorizationEvidence> ReadAsync(ProjectId project, CancellationToken cancellation);
}
