using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Domain.Collaboration;

public sealed record RemediationAction(string Id, string Kind, string OwnerRole, string Path, string WorkItemId,
    string IssueId, int FindingIndex, string Severity, IReadOnlyList<string> DependsOn, string? RootCauseHypothesis,
    string? ClassificationJobId, string? ClassificationLeaseId, string State);

/// <summary>Deterministic source-bound follow-up work. This is a projection of durable classifications, not a
/// replacement implementation plan or evidence that work was performed. Completed original packages stay intact.</summary>
public sealed record AdaptiveRemediationPlan(string SessionId, int SessionRevision, CollaborationBinding Source,
    string ProposalId, string ProposalSha256, string TriageSha256, int TriageRevision,
    IReadOnlyList<RemediationAction> Actions, IReadOnlyList<string> RepairCandidatePaths)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
    public bool SourceWriteAuthorized => false;
    public bool ExecutionEnabled => false;
    public bool Verified => false;
    public bool ApprovedPlanChanged => false;

    public static AdaptiveRemediationPlan Build(CollaborationSession session, CollaborationBinding current,
        EngineeringRunState source, RepairProposal proposal)
    {
        session.RequireAwaitingDecision(session.Revision);
        return BuildCore(session, current, source, proposal, session.Revision);
    }

    /// <summary>Reconstructs historical plan evidence only, never a new actionable plan.</summary>
    public static AdaptiveRemediationPlan Reconstruct(CollaborationSession session, CollaborationBinding current,
        EngineeringRunState source, RepairProposal proposal, int recordedRevision)
    {
        if (recordedRevision < 1 || recordedRevision > session.Revision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        return BuildCore(session, current, source, proposal, recordedRevision);
    }

    private static AdaptiveRemediationPlan BuildCore(CollaborationSession session, CollaborationBinding current,
        EngineeringRunState source, RepairProposal proposal, int revision)
    {
        session.RequireCurrent(current);
        source.RequireBinding();
        var snapshot = proposal.Snapshot();
        if (proposal.ProjectId != current.ProjectId || proposal.RunId != current.RunId ||
            source.Run.ProjectId != current.ProjectId || source.Run.Id != current.RunId ||
            source.SourceFingerprint() != current.SourceSha256 || source.Run.PlanSha256 != current.PlanSha256 ||
            snapshot.SourceSha256 != current.SourceSha256 || snapshot.LineageSha256 != current.LineageSha256 ||
            snapshot.PlanSha256 != current.PlanSha256 ||
            snapshot.SpecificationSha256 != source.Run.SpecificationSha256 ||
            snapshot.ArchitectureSha256 != source.Run.ArchitectureSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var decisions = proposal.Decisions();
        var complete = decisions.Count == snapshot.Findings.Count;
        // Never infer that an implementation defect overrides a verification, specification or plan blocker
        // on the same file. The owner may pursue clarification or further independent evidence first.
        var blocked = decisions.Where(d => d.Classification is "NeedsVerification" or "SpecificationAmbiguity" or "PlanChangeRequired")
            .Select(d => d.Path).ToHashSet(StringComparer.Ordinal);
        var candidates = complete
            ? proposal.CandidatePaths().Where(path => !blocked.Contains(path)).ToArray()
            : Array.Empty<string>();
        var actions = new List<RemediationAction>();
        foreach (var finding in snapshot.Findings.OrderBy(f => SeverityOrder(f.Finding.Severity))
            .ThenBy(f => f.Reference.Path, StringComparer.Ordinal).ThenBy(f => f.Reference.FindingIndex))
        {
            var path = finding.Reference.Path;
            var file = source.Sources.SingleOrDefault(f => f.Path == path && f.Sha256 == finding.Reference.FileSha256)
                ?? throw new DomainException(ErrorCode.SourceChanged);
            var decision = decisions.SingleOrDefault(d => d.Path == path && d.FindingIndex == finding.Reference.FindingIndex);
            var receipt = decision?.Delegated;
            var (kind, role, state) = decision?.Classification switch
            {
                null => ("ClassifyFinding", "TechnicalLead", "AwaitingClassification"),
                "ImplementationDefect" => ("ScopedRepair", "SoftwareEngineer",
                    candidates.Contains(path, StringComparer.Ordinal) ? "AwaitingExactGrantAndDecision" : "BlockedByTriage"),
                "NeedsVerification" => ("InvestigateEvidence", "TechnicalLead", "NeedsIndependentEvidence"),
                "SpecificationAmbiguity" => ("ClarifySpecification", "HumanOwner", "NeedsOwnerClarification"),
                "PlanChangeRequired" => ("ProposePlanChange", "HumanOwner", "NeedsOwnerPlanDecision"),
                "NonBlockingImprovement" => ("Disposition", "HumanOwner", "NeedsOwnerDisposition"),
                _ => throw new DomainException(ErrorCode.InvalidState),
            };
            var actionId = CanonicalJson.Hash(new
            {
                proposalId = proposal.Id,
                finding.Reference.Path,
                finding.Reference.FindingIndex,
                kind,
            }).Value;
            actions.Add(new(actionId, kind, role, path, file.LastWorkItemId, finding.IssueId,
                finding.Reference.FindingIndex, finding.Finding.Severity, [], receipt?.RootCauseHypothesis,
                receipt?.JobId, receipt?.LeaseId, state));
            if (kind == "ScopedRepair")
            {
                var recheckId = CanonicalJson.Hash(new { actionId, kind = "IndependentRecheck" }).Value;
                actions.Add(new(recheckId, "IndependentRecheck", snapshot.Origin, path, file.LastWorkItemId, finding.IssueId,
                    finding.Reference.FindingIndex, finding.Finding.Severity, [actionId], null,
                    null, null, "AwaitingCommittedRepair"));
            }
        }

        // Every repair depends on outstanding classification across the proposal and on unresolved
        // evidence/owner decisions for its own path. These are proposed dependencies, never completion claims.
        var final = actions.Select(action => action.Kind != "ScopedRepair" ? action : action with
        {
            DependsOn = actions.Where(other => other.Kind == "ClassifyFinding" ||
                (other.Path == action.Path && other.Kind is "InvestigateEvidence" or "ClarifySpecification" or "ProposePlanChange"))
                .Select(other => other.Id).ToArray(),
        }).ToArray();
        return new(session.Id, revision, current, proposal.Id, proposal.SnapshotSha256,
            proposal.TriageSha256, proposal.Revision, final, candidates);
    }

    private static int SeverityOrder(string severity) => severity switch
    {
        "Critical" => 0,
        "Major" => 1,
        _ => 2,
    };
}
