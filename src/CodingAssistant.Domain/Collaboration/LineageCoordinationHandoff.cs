using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>Exact, immutable evidence for transferring coordination, not source-write authority.</summary>
public sealed record LineageCoordinationHandoff(
    string AuthorizationSha256, int Admission, string PreviousSessionId, int PreviousSessionRevision,
    string ChildSessionId, CollaborationBinding Parent, CollaborationBinding Child,
    string RepairJobId, string RepairBindingSha256, string RecheckJobId,
    string RecheckBindingSha256, string RecheckVerdictsSha256, string SpecificationSha256,
    string ArchitectureSha256, int RemainingAdmissions)
{
    public string Digest() => CanonicalJson.Hash(this).Value;

    public static LineageCoordinationHandoff Capture(LineageRepairAuthorization authority,
        CollaborationSession previous, string childSessionId, CollaborationBinding child,
        LineageCycleEvidence evidence, LineageConvergenceDecision convergence) =>
        Build(authority, previous, childSessionId, child, evidence, convergence, retired: false);

    /// <summary>Reconstructs an existing receipt without reviving the retired coordination epoch.</summary>
    public static LineageCoordinationHandoff Reconstruct(LineageRepairAuthorization authority,
        CollaborationSession previous, string childSessionId, CollaborationBinding child,
        LineageCycleEvidence evidence, LineageConvergenceDecision convergence) =>
        Build(authority, previous, childSessionId, child, evidence, convergence, retired: true);

    private static LineageCoordinationHandoff Build(LineageRepairAuthorization authority,
        CollaborationSession previous, string childSessionId, CollaborationBinding child,
        LineageCycleEvidence evidence, LineageConvergenceDecision convergence, bool retired)
    {
        authority.RequireActive();
        var approval = authority.Approval();
        var entries = authority.Admissions();
        if (evidence.Admission < 1 || evidence.Admission > entries.Count || (!retired && evidence.Admission != entries.Count))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var last = entries[evidence.Admission - 1];
        if (retired)
        {
            if (previous.State != CollaborationSessionState.Continued || previous.Revision != last.SessionRevision + 1)
            {
                throw new DomainException(ErrorCode.StaleRevision);
            }
        }
        else
        {
            previous.RequireAwaitingDecision(last.SessionRevision);
        }
        var parent = previous.Binding();
        previous.RequireCurrent(parent);
        if (previous.Id != last.SessionId || previous.ProjectId != authority.ProjectId ||
            !HexId.IsValid(childSessionId) || childSessionId == previous.Id ||
            evidence.Admission != last.Number || evidence.JobId != last.JobId ||
            evidence.AuthoritySha256 != approval.Scope.Digest() ||
            evidence.BindingSha256 != last.BindingSha256 || evidence.Binding.Digest() != last.BindingSha256 ||
            evidence.State != JobState.Succeeded || evidence.RecheckState != JobState.Succeeded ||
            evidence.Child != child || evidence.RemainingConcerns is null ||
            !HexId.IsValid(evidence.RecheckJobId) || !Sha256Hex.IsValid(evidence.RecheckBindingSha256) ||
            !Sha256Hex.IsValid(evidence.RecheckVerdictsSha256) ||
            evidence.Binding.ParentRunId != parent.RunId || evidence.Binding.ParentSourceSha256 != parent.SourceSha256 ||
            evidence.Binding.ParentLineageSha256 != parent.LineageSha256 ||
            evidence.Binding.ChildRunId != child.RunId || last.ChildRunId != child.RunId ||
            evidence.Binding.ProjectId != parent.ProjectId.Value || evidence.Binding.PlanSha256 != parent.PlanSha256 ||
            child.ProjectId != parent.ProjectId || child.PlanSha256 != parent.PlanSha256 ||
            child.PolicyRevision != parent.PolicyRevision || child.PolicySha256 != parent.PolicySha256 ||
            !Sha256Hex.IsValid(child.SourceSha256) || !Sha256Hex.IsValid(child.LineageSha256) ||
            child.LineageSha256 == parent.LineageSha256 ||
            !Sha256Hex.IsValid(evidence.Binding.SpecificationSha256) ||
            !Sha256Hex.IsValid(evidence.Binding.ArchitectureSha256) ||
            convergence.Current != child || convergence.ConsumedAdmissions != last.Number ||
            convergence.RemainingAdmissions != approval.Scope.MaxAdmissions - last.Number ||
            convergence.State != "Ready" || convergence.RemainingAdmissions < 1)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return new(authority.ApprovalSha256, last.Number, previous.Id, last.SessionRevision,
            childSessionId, parent, child, last.JobId, last.BindingSha256, evidence.RecheckJobId!,
            evidence.RecheckBindingSha256!, evidence.RecheckVerdictsSha256!,
            evidence.Binding.SpecificationSha256, evidence.Binding.ArchitectureSha256,
            convergence.RemainingAdmissions);
    }
}
