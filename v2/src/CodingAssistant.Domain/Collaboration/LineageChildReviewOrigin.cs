using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>Host-derived review authority from an exact durable handoff. No repair or execution authority.</summary>
public sealed record LineageChildReviewOrigin(string AuthorizationId, string AuthorizationSha256, int Admission,
    string HandoffSha256, string SessionId, int SessionRevision, CollaborationBinding Source,
    AgentRole Reviewer, string PredecessorJobId, string PredecessorBindingSha256)
{
    public static LineageChildReviewOrigin Capture(LineageRepairAuthorization authority,
        LineageCoordinationHandoff handoff, CollaborationSession session, AgentRole role,
        string predecessorJobId, string predecessorBindingSha256)
    {
        authority.RequireActive();
        session.RequireAwaitingDecision(1);
        session.RequireCurrent(handoff.Child);
        if (handoff.AuthorizationSha256 != authority.ApprovalSha256 ||
            handoff.Admission != authority.Admissions().Count || handoff.ChildSessionId != session.Id ||
            handoff.RemainingAdmissions < 1 || handoff.Child.ProjectId != authority.ProjectId ||
            role is not (AgentRole.LeadSoftwareEngineer or AgentRole.QaEngineer) ||
            !HexId.IsValid(predecessorJobId) || !Sha256Hex.IsValid(predecessorBindingSha256) ||
            (role == AgentRole.LeadSoftwareEngineer && (predecessorJobId != handoff.RecheckJobId ||
                predecessorBindingSha256 != handoff.RecheckBindingSha256)))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return new(authority.Id, authority.ApprovalSha256, handoff.Admission, handoff.Digest(),
            session.Id, session.Revision, handoff.Child, role, predecessorJobId, predecessorBindingSha256);
    }
}
