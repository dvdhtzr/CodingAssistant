using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>Validated product evidence, not raw response or proof of the root cause. Stored in append-only triage JSON.</summary>
public sealed record DelegatedTriageReceipt(DelegatedTriageBinding Binding, string JobId, string LeaseId, string Model,
    string ModelDigest, string ResponseSha256, string RootCauseHypothesis, string ProposalDigest)
{
    public static DelegatedTriageReceipt Create(DelegatedTriageProposal proposal, string jobId, string leaseId,
        string model, string modelDigest, string responseSha256) =>
        new(proposal.Binding, jobId, leaseId, model, modelDigest, responseSha256,
            proposal.Draft.RootCauseHypothesis, CanonicalJson.Hash(proposal).Value);

    public void Require(DelegatedTriageProposal proposal)
    {
        if (Binding != proposal.Binding || RootCauseHypothesis != proposal.Draft.RootCauseHypothesis ||
            ProposalDigest != CanonicalJson.Hash(proposal).Value || !HexId.IsValid(JobId) || !HexId.IsValid(LeaseId) ||
            !ModelName.IsValidLocal(Model) || !Sha256Hex.IsValid(ModelDigest) || !Sha256Hex.IsValid(ResponseSha256) ||
            !ImplementationOutline.IsText(RootCauseHypothesis, 12, 500))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    public void RequireStored(RepairProposal proposal, RepairTriageDecision decision, int revision, string prefixSha256)
    {
        if (Binding.Source.ProjectId != proposal.ProjectId || Binding.Source.RunId != proposal.RunId ||
            Binding.ProposalId != proposal.Id || Binding.ProposalSha256 != proposal.SnapshotSha256 ||
            Binding.TriageRevision != revision || Binding.TriageSha256 != prefixSha256 ||
            Binding.IssueId != decision.IssueId || Binding.Finding.Path != decision.Path ||
            Binding.Finding.FindingIndex != decision.FindingIndex ||
            !proposal.Snapshot().Findings.Any(f => f.IssueId == decision.IssueId && f.Reference == Binding.Finding))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        Require(new(Binding, new(decision.Classification, decision.Rationale, RootCauseHypothesis)));
    }
}
