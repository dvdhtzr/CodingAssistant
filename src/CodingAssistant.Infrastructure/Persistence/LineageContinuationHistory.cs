using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Historical validation is read-only. Every subsequent admitted cycle retains its exact TL receipt,
/// both independent reviews, all classification receipts, and the original assignment and epoch binding.</summary>
internal static class LineageContinuationHistory
{
    internal static async Task<LineageContinuationIntent> RequireAsync(AppDbContext db, LineageRepairAuthorization authority,
        LineageAdmission admission, RepairCycleBinding binding, IReadOnlyList<LineageCycleEvidence> preceding,
        CancellationToken cancellation)
    {
        var origin = binding.DelegatedOrigin ?? throw new DomainException(ErrorCode.SourceChanged);
        var approval = authority.Approval();
        var prior = LineageConvergence.Evaluate(approval.Scope, approval.Scope.Digest(), approval.InitialConcerns, preceding);
        var epoch = await db.LineageCoordinationEpochs.SingleOrDefaultAsync(e => e.ProjectId == authority.ProjectId &&
            e.AuthorizationId == authority.Id && e.Admission == admission.Number - 1 && e.ChildSessionId == admission.SessionId,
            cancellation) ?? throw new DomainException(ErrorCode.SourceChanged);
        var handoff = epoch.Receipt();
        var session = await EfCollaborationStore.FindAsync(db, authority.ProjectId, admission.SessionId, cancellation);
        session.RequireCurrent(handoff.Child);
        var decisionId = JobId.Parse(origin.DecisionId);
        var (decision, receipt) = await DelegatedReviewEvidence.ReadDecisionAsync(db, session, decisionId, cancellation,
            historicalRevision: admission.SessionRevision);
        var intent = decision.Continuation ?? throw new DomainException(ErrorCode.SourceChanged);
        if (prior.State != "Ready" || prior.Current != handoff.Child || prior.NextStrategy != admission.Strategy ||
            handoff.AuthorizationSha256 != authority.ApprovalSha256 || handoff.RepairJobId != preceding[^1].JobId ||
            handoff.RecheckVerdictsSha256 != preceding[^1].RecheckVerdictsSha256 ||
            intent.AuthorizationId != authority.Id || intent.AuthorizationSha256 != authority.ApprovalSha256 ||
            intent.Admission != admission.Number || intent.HandoffSha256 != handoff.Digest() ||
            intent.SessionId != session.Id || intent.SessionRevision != admission.SessionRevision ||
            intent.SessionBindingSha256 != session.BindingSha256 || intent.RequestId() != decision.Context.MessageId ||
            intent.ProposalId != binding.ProposalId || intent.ProposalSha256 != binding.ProposalSha256 ||
            intent.TriageSha256 != binding.TriageSha256 || intent.TriageRevision != binding.TriageRevision ||
            intent.Strategy != admission.Strategy || !intent.Paths.SequenceEqual(binding.AuthorizedPaths, StringComparer.Ordinal) ||
            intent.AssignmentRunId != approval.Scope.Root.Source.RunId || intent.AssignmentSequence != decision.Context.AssignmentSequence ||
            intent.WorkItemId != decision.Context.WorkItemId || decision.Context.RunId != handoff.Child.RunId ||
            decision.Context.SourceSha256 != handoff.Child.SourceSha256 || decision.Context.PlanSha256 != handoff.Child.PlanSha256 ||
            decision.Context.PolicyRevision != handoff.Child.PolicyRevision || decision.Context.PolicySha256 != handoff.Child.PolicySha256 ||
            receipt.Proposal.To != AgentRole.ProductOwner || receipt.Proposal.Draft.Kind != "RepairRequested" ||
            receipt.Proposal.Draft.RequestedRole != AgentRole.SoftwareEngineer.ToString() ||
            receipt.Depth != 0 || receipt.Proposal.Draft.ReplyTo is not null || receipt.Proposal.Draft.EvidenceSequence is not null ||
            AgentCommunication.Validate(decision.Context, receipt.Proposal.Draft) != receipt.Proposal ||
            !await db.Jobs.AnyAsync(j => j.Id == decisionId && j.ProjectId == authority.ProjectId && j.State == JobState.Succeeded, cancellation))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var assignment = await db.EngineeringMessages.SingleOrDefaultAsync(m => m.ProjectId == authority.ProjectId &&
            m.RunId == intent.AssignmentRunId && m.Sequence == intent.AssignmentSequence &&
            m.WorkItemId == intent.WorkItemId && m.Kind == EngineeringMessageKind.TaskAssignment &&
            m.From == AgentRole.TechnicalLead && m.To == AgentRole.SoftwareEngineer && m.PlanSha256 == binding.PlanSha256 &&
            m.SpecificationSha256 == binding.SpecificationSha256 && m.ArchitectureSha256 == binding.ArchitectureSha256,
            cancellation) ?? throw new DomainException(ErrorCode.SourceChanged);
        var hash = await EfLineageChildInvestigationStore.HistoricalInvestigationHashAsync(db, authority, handoff, prior,
            assignment.SourceSha256, intent, cancellation);
        if (hash != intent.InvestigationSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var grant = new DelegatedRepairGrantBinding(authority.Id, session.Id, admission.SessionRevision, session.BindingSha256,
            handoff.Child, approval.Scope.Root.AllowedPaths);
        var admissionSha = CanonicalJson.Hash(new
        {
            grantSha256 = grant.Digest(),
            decisionSequence = receipt.Sequence,
            decisionLeaseId = receipt.LeaseId,
            decisionProposalSha256 = CanonicalJson.Hash(receipt.Proposal).Value,
            proposalSha256 = binding.ProposalSha256,
            binding.TriageSha256,
            triageRevision = binding.TriageRevision,
            paths = binding.AuthorizedPaths.Order(StringComparer.Ordinal).ToArray(),
        }).Value;
        if (origin.GrantSha256 != grant.Digest() || origin.AdmissionSha256 != admissionSha)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return intent;
    }
}
