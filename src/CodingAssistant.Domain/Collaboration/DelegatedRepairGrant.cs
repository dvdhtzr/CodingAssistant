using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>
/// One proposed, exact-parent repair grant. An owner may authorize a subset of existing paths in advance,
/// but neither an approval nor a Technical Lead message alone is a source-write admission.
/// The durable store must verify the corresponding authorization and accepted decision before any admission.
/// </summary>
public sealed record DelegatedRepairGrantBinding(string GrantId, string SessionId, int SessionRevision,
    string SessionBindingSha256, CollaborationBinding Source, IReadOnlyList<string> AllowedPaths)
{
    public const int MaxFiles = 3;

    // The current session is tied to one parent. A child changes its source binding, so carrying a grant
    // forward requires a separately designed lineage-wide authorization and budget. Never silently renew it.
    public int MaxCycles => 1;
    public string Digest() => CanonicalJson.Hash(this).Value;

    public static DelegatedRepairGrantBinding Preview(string grantId, CollaborationSession session,
        CollaborationBinding current, DelegationState delegation, EngineeringRunState source,
        IReadOnlyList<string> paths)
    {
        _ = HexId.Require(grantId);
        RequireScope(session, current, delegation, source);
        if (paths.Count is < 1 or > MaxFiles || paths.Distinct(StringComparer.Ordinal).Count() != paths.Count ||
            paths.Any(path => !SourceRules.IsSafePath(path) || !source.Sources.Any(file => file.Path == path)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new(grantId, session.Id, session.Revision, session.BindingSha256, current,
            Array.AsReadOnly(paths.Order(StringComparer.Ordinal).ToArray()));
    }

    public void RequireApproval(string? hash, string? confirmation)
    {
        if (hash != Digest() || confirmation != "AUTHORIZE REPAIR " + hash)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }
    }

    /// <summary>
    /// A store must prove the persisted owner approval, absence of revocation, exact accepted decision job/lease,
    /// independent current review and classified proposal, and consumed count in the admission transaction.
    /// The returned digest is a binding candidate, not permission to write. Count admission, not success.
    /// </summary>
    public string RequireAdmission(string approvedSha256, int consumedAdmissions, CollaborationSession session,
        CollaborationBinding current, DelegationState delegation, EngineeringRunState source,
        CommunicationReceipt decision, RepairProposal proposal, IReadOnlyList<string> requestedPaths)
    {
        RequireApproval(approvedSha256, "AUTHORIZE REPAIR " + approvedSha256);
        var recaptured = Preview(GrantId, session, current, delegation, source, AllowedPaths);
        if (recaptured.Digest() != approvedSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (consumedAdmissions != 0)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        var scope = decision.Proposal.Context;
        if (decision.SessionId != SessionId || decision.SessionRevision != SessionRevision ||
            decision.Sequence < 1 || !HexId.IsValid(decision.LeaseId) || decision.CreatedUtc is not { } created ||
            created < session.UpdatedUtc || decision.Depth != 0 || decision.Proposal.Draft.ReplyTo is not null ||
            decision.Proposal.Draft.EvidenceSequence is not null ||
            AgentCommunication.Validate(scope, decision.Proposal.Draft) != decision.Proposal ||
            scope.From != AgentRole.TechnicalLead || decision.Proposal.To != AgentRole.ProductOwner ||
            decision.Proposal.Draft.Kind != "RepairRequested" ||
            decision.Proposal.Draft.RequestedRole != AgentRole.SoftwareEngineer.ToString() ||
            scope.ProjectId != Source.ProjectId ||
            scope.RunId != Source.RunId || scope.SourceSha256 != Source.SourceSha256 ||
            scope.PlanSha256 != Source.PlanSha256 || scope.PolicyRevision != Source.PolicyRevision ||
            scope.PolicySha256 != Source.PolicySha256)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var snapshot = proposal.Snapshot();
        var candidates = proposal.CandidatePaths();
        if (proposal.ProjectId != Source.ProjectId || proposal.RunId != Source.RunId ||
            snapshot.SourceSha256 != Source.SourceSha256 || snapshot.LineageSha256 != Source.LineageSha256 ||
            snapshot.PlanSha256 != Source.PlanSha256 || snapshot.SpecificationSha256 != source.Run.SpecificationSha256 ||
            snapshot.ArchitectureSha256 != source.Run.ArchitectureSha256 ||
            requestedPaths.Count is < 1 or > MaxFiles ||
            requestedPaths.Distinct(StringComparer.Ordinal).Count() != requestedPaths.Count ||
            requestedPaths.Any(path => !AllowedPaths.Contains(path, StringComparer.Ordinal) ||
                !candidates.Contains(path, StringComparer.Ordinal)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return CanonicalJson.Hash(new
        {
            grantSha256 = approvedSha256,
            decisionSequence = decision.Sequence,
            decisionLeaseId = decision.LeaseId,
            decisionProposalSha256 = CanonicalJson.Hash(decision.Proposal).Value,
            proposalSha256 = proposal.SnapshotSha256,
            proposal.TriageSha256,
            triageRevision = proposal.Revision,
            paths = requestedPaths.Order(StringComparer.Ordinal).ToArray(),
        }).Value;
    }

    private static void RequireScope(CollaborationSession session, CollaborationBinding current,
        DelegationState delegation, EngineeringRunState source)
    {
        session.RequireAwaitingDecision(session.Revision);
        session.RequireCurrent(current);
        source.RequireBinding();
        if (source.Run.ProjectId != current.ProjectId || source.Run.Id != current.RunId ||
            source.Run.PlanSha256 != current.PlanSha256 || source.SourceFingerprint() != current.SourceSha256 ||
            source.Run.Status != EngineeringRunStatus.Generated || !source.HasReviewableSource ||
            delegation.ProjectId != current.ProjectId || delegation.Latest is not { } policy || !policy.HasValidBinding())
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        delegation.Authorize(AgentRole.TechnicalLead, DelegatedOperation.ScheduleWork, current.PolicyRevision, current.PolicySha256);
        delegation.Authorize(AgentRole.TechnicalLead, DelegatedOperation.SendMessage, current.PolicyRevision, current.PolicySha256);
        delegation.Authorize(AgentRole.TechnicalLead, DelegatedOperation.RequestRepair, current.PolicyRevision, current.PolicySha256);
        delegation.Authorize(AgentRole.SoftwareEngineer, DelegatedOperation.WriteSource, current.PolicyRevision, current.PolicySha256);
    }
}
