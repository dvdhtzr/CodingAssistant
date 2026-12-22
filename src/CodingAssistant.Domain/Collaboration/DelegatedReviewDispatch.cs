using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>
/// Exact origin of one delegated independent review. The durable store must prove the decision job and
/// accepted inference receipt (or the recorded host choice, which has no lease), and reconstruct the current source binding in the same transaction.
/// This contract never admits a repair, closes a finding or authorizes execution.
/// </summary>
public sealed record DelegatedReviewOrigin(string SessionId, int SessionRevision, string SessionBindingSha256,
    string DecisionJobId, long MessageSequence, string MessageId, string ProposalSha256, string? LeaseId,
    CollaborationBinding Source, AgentRole Reviewer)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
}

public static class DelegatedReviewDispatch
{
    /// <summary>Only an exact structured review request to an independent reviewer maps to an action.
    /// Free-text summaries are never interpreted as commands.</summary>
    public static AgentRole? Target(CommunicationProposal proposal) =>
        proposal.Context.From == AgentRole.TechnicalLead && proposal.To == AgentRole.ProductOwner &&
        proposal.Draft.Kind == "ReviewRequested" && proposal.Draft.RequestedRole is { } requested &&
        Enum.TryParse<AgentRole>(requested, out var target) && target is AgentRole.LeadSoftwareEngineer or AgentRole.QaEngineer
            ? target
            : null;

    /// <summary>Capture an immutable dispatch origin from a store-verified decision receipt.
    /// Non-dispatchable proposals remain messages; neither caller nor model can select a substitute recipient.</summary>
    public static DelegatedReviewOrigin Capture(CollaborationSession session, CollaborationBinding current,
        DelegationState delegation, string decisionJobId, CommunicationReceipt receipt)
    {
        _ = HexId.Require(decisionJobId);
        session.RequireAwaitingDecision(receipt.SessionRevision);
        session.RequireCurrent(current);
        var proposal = receipt.Proposal;
        var scope = proposal.Context;
        if (receipt.Sequence < 1 || receipt.SessionId != session.Id ||
            (proposal.HostReason is null ? !HexId.IsValid(receipt.LeaseId) : receipt.LeaseId is not null) ||
            receipt.CreatedUtc is not { } created || created < session.UpdatedUtc ||
            receipt.Depth != 0 || proposal.Draft.ReplyTo is not null || proposal.Draft.EvidenceSequence is not null ||
            !proposal.IsValid() ||
            scope.ProjectId != current.ProjectId || scope.RunId != current.RunId ||
            scope.PlanSha256 != current.PlanSha256 || scope.SourceSha256 != current.SourceSha256 ||
            scope.PolicyRevision != current.PolicyRevision || scope.PolicySha256 != current.PolicySha256 ||
            delegation.ProjectId != current.ProjectId || delegation.CurrentPlan?.PlanSha256 != current.PlanSha256 ||
            delegation.Latest is not { } policy || !policy.HasValidBinding())
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var target = Target(proposal) ?? throw new DomainException(ErrorCode.InvalidInput);
        delegation.Authorize(AgentRole.TechnicalLead, DelegatedOperation.SendMessage, current.PolicyRevision, current.PolicySha256);
        delegation.Authorize(AgentRole.TechnicalLead, DelegatedOperation.ScheduleWork, current.PolicyRevision, current.PolicySha256);
        delegation.Authorize(target, target == AgentRole.LeadSoftwareEngineer
            ? DelegatedOperation.ReviewCode : DelegatedOperation.ReviewAcceptance, current.PolicyRevision, current.PolicySha256);
        return new(session.Id, session.Revision, session.BindingSha256, decisionJobId, receipt.Sequence,
            scope.MessageId, CanonicalJson.Hash(proposal).Value, receipt.LeaseId, current, target);
    }

    /// <summary>Repeat the same capture before invoking a reviewer and before persisting its report.</summary>
    public static void RequireCurrent(DelegatedReviewOrigin origin, CollaborationSession session,
        CollaborationBinding current, DelegationState delegation, CommunicationReceipt receipt)
    {
        if (Capture(session, current, delegation, origin.DecisionJobId, receipt) != origin)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }
}
