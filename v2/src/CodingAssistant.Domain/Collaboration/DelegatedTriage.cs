using System.Text.Json;
using System.Text.Json.Serialization;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>Exact host-selected finding occurrence. A later store must independently establish the current
/// independent review and accepted inference evidence. Neither this binding nor a draft grants authority.</summary>
public sealed record DelegatedTriageBinding(string RequestId, string SessionId, int SessionRevision,
    string SessionBindingSha256, CollaborationBinding Source, string ProposalId, string ProposalSha256,
    string TriageSha256, int TriageRevision, string IssueId, EngineeringFindingReference Finding)
{
    public string Digest() => CanonicalJson.Hash(this).Value;

    public string ReferenceId() => "collaboration-triage:" + Digest();

    public static DelegatedTriageBinding Capture(string requestId, CollaborationSession session,
        CollaborationBinding current, DelegationState delegation, EngineeringRunState source,
        RepairProposal proposal, string path, int index)
    {
        _ = HexId.Require(requestId);
        session.RequireAwaitingDecision(session.Revision);
        session.RequireCurrent(current);
        if (CollaborationBinding.Capture(source, current.LineageSha256, true, delegation) != current)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        // Classification is a coordination action, not a delegated source write.
        delegation.Authorize(AgentRole.TechnicalLead, DelegatedOperation.ScheduleWork,
            current.PolicyRevision, current.PolicySha256);
        delegation.Authorize(AgentRole.TechnicalLead, DelegatedOperation.SendMessage,
            current.PolicyRevision, current.PolicySha256);
        var snapshot = proposal.Snapshot();
        if (proposal.ProjectId != current.ProjectId || proposal.RunId != current.RunId ||
            snapshot.PlanSha256 != current.PlanSha256 || snapshot.SourceSha256 != current.SourceSha256 ||
            snapshot.LineageSha256 != current.LineageSha256 ||
            snapshot.SpecificationSha256 != source.Run.SpecificationSha256 ||
            snapshot.ArchitectureSha256 != source.Run.ArchitectureSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var finding = snapshot.Findings.SingleOrDefault(f => f.Reference.Path == path && f.Reference.FindingIndex == index)
            ?? throw new DomainException(ErrorCode.InvalidInput);
        if (!finding.Reference.Current || !finding.Reference.LatestReview ||
            finding.Reference.ReviewId != snapshot.ReviewId || finding.Finding.Path != path ||
            finding.IssueId != finding.Finding.Id(current.ProjectId.Value, current.RunId, current.SourceSha256, current.PlanSha256) ||
            !HexId.IsValid(finding.Reference.LeaseId) || !Sha256Hex.IsValid(finding.Reference.ResponseSha256) ||
            !source.Sources.Any(f => f.Path == path && f.Sha256 == finding.Reference.FileSha256 &&
                f.Sha256 == finding.Finding.FileSha256) ||
            proposal.Decisions().Any(d => d.Path == path && d.FindingIndex == index))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        return new(requestId, session.Id, session.Revision, session.BindingSha256, current, proposal.Id,
            proposal.SnapshotSha256, proposal.TriageSha256, proposal.Revision, finding.IssueId, finding.Reference);
    }

    public void RequireCurrent(CollaborationSession session, CollaborationBinding current, DelegationState delegation,
        EngineeringRunState source, RepairProposal proposal)
    {
        session.RequireAwaitingDecision(SessionRevision);
        if (Capture(RequestId, session, current, delegation, source, proposal, Finding.Path, Finding.FindingIndex) != this)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }
}

/// <summary>The model supplies only an advisory classification, a root-cause hypothesis and rationale.
/// It cannot supply identity, scope, actions, approval, evidence receipts or plan modifications.</summary>
public sealed record DelegatedTriageDraft(string Classification, string Rationale, string RootCauseHypothesis);

public sealed record DelegatedTriageProposal(DelegatedTriageBinding Binding, DelegatedTriageDraft Draft)
{
    public string NextStep => Draft.Classification switch
    {
        "ImplementationDefect" => "ConsiderScopedRepair",
        "NeedsVerification" => "InvestigateEvidence",
        "SpecificationAmbiguity" => "OwnerClarificationRequired",
        "PlanChangeRequired" => "OwnerPlanDecisionRequired",
        "NonBlockingImprovement" => "OwnerDispositionRequired",
        _ => throw new DomainException(ErrorCode.InvalidInput),
    };

    public bool SourceWriteAuthorized => false;
    public bool PlanChangeAuthorized => false;
    public bool Verified => false;
}

/// <summary>Strict single-finding response contract. Raw response text is not durable product data.</summary>
public static class DelegatedTriageReply
{
    public const int MaxReplyCharacters = 4096;

    public static DelegatedTriageProposal Parse(DelegatedTriageBinding binding, RepairProposal proposal,
        EngineeringRunState source, string rawReply)
    {
        if (string.IsNullOrWhiteSpace(rawReply) || rawReply.Length > MaxReplyCharacters ||
            proposal.Id != binding.ProposalId || proposal.SnapshotSha256 != binding.ProposalSha256 ||
            proposal.TriageSha256 != binding.TriageSha256 || proposal.Revision != binding.TriageRevision ||
            source.Run.ProjectId != binding.Source.ProjectId || source.Run.Id != binding.Source.RunId ||
            source.Run.PlanSha256 != binding.Source.PlanSha256 || source.SourceFingerprint() != binding.Source.SourceSha256)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        try
        {
            using var document = JsonDocument.Parse(rawReply, new JsonDocumentOptions { MaxDepth = 4 });
            _ = CanonicalJson.Canonicalize(document.RootElement);
            var draft = document.RootElement.Deserialize<DelegatedTriageDraft>(new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            }) ?? throw new DomainException(ErrorCode.ModelOutputRejected);
            if (draft.Classification is not ("ImplementationDefect" or "NeedsVerification" or "SpecificationAmbiguity" or
                "PlanChangeRequired" or "NonBlockingImprovement") ||
                !ImplementationOutline.IsText(draft.Rationale, 12, 500) ||
                !ImplementationOutline.IsText(draft.RootCauseHypothesis, 12, 500))
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            var finding = proposal.Snapshot().Findings.SingleOrDefault(f => f.IssueId == binding.IssueId &&
                f.Reference == binding.Finding) ?? throw new DomainException(ErrorCode.SourceChanged);
            var file = source.Sources.SingleOrDefault(f => f.Path == finding.Reference.Path &&
                f.Sha256 == finding.Reference.FileSha256) ?? throw new DomainException(ErrorCode.SourceChanged);
            if (Sha256Hex.Of(file.Content).Value != file.Sha256 ||
                (draft.Classification == "ImplementationDefect" &&
                    (string.IsNullOrWhiteSpace(finding.Finding.SourceExcerpt) ||
                    !file.Content.Contains(finding.Finding.SourceExcerpt, StringComparison.Ordinal))))
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            return new(binding, draft with
            {
                Rationale = draft.Rationale.Trim(),
                RootCauseHypothesis = draft.RootCauseHypothesis.Trim(),
            });
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }
    }
}
