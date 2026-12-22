using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal static class DelegatedReviewEvidence
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Historical manual payloads deserialize with a null origin and keep their original canonical digest.
    internal static LeadReviewBinding ReadReviewBinding(Job job, AgentRole role)
    {
        var binding = JsonSerializer.Deserialize<LeadReviewBinding>(job.PayloadJson, Json)
            ?? throw new DomainException(ErrorCode.SourceChanged);
        if (binding.Digest(role) != job.BindingSha256 ||
            (binding.DelegatedOrigin is { } origin && (origin.Reviewer != role ||
                origin.Source.ProjectId != job.ProjectId || origin.Source.RunId != binding.RunId ||
                origin.Source.SourceSha256 != binding.SourceSha256 || origin.Source.PlanSha256 != binding.PlanSha256 ||
                origin.Source.LineageSha256 != binding.LineageSha256)) ||
            (binding.LineageOrigin is { } lineage && (binding.DelegatedOrigin is not null || lineage.Reviewer != role ||
                lineage.Source.ProjectId != job.ProjectId || lineage.Source.RunId != binding.RunId ||
                lineage.Source.SourceSha256 != binding.SourceSha256 || lineage.Source.PlanSha256 != binding.PlanSha256 ||
                lineage.Source.LineageSha256 != binding.LineageSha256)))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (binding.CoordinationOrigin is { } coordination &&
            (!coordination.MatchesRole(role) || binding.DelegatedOrigin is not null ||
                binding.LineageOrigin is not null || binding.KnowledgeGrant is not null ||
                !HexId.IsValid(coordination.GrantId) || coordination.GrantRevision < 1 ||
                !Sha256Hex.IsValid(coordination.GrantSha256) || !HexId.IsValid(coordination.SourceIntentId) ||
                !HexId.IsValid(coordination.SourceJobId) || !Sha256Hex.IsValid(coordination.SourceResultSha256)))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (binding.KnowledgeGrant is { } grant)
        {
            if (job.ProjectId is not { } project || binding.DelegatedOrigin is not null || binding.LineageOrigin is not null)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            grant.RequireBinding(project, role, (binding with { KnowledgeGrant = null }).Digest(role),
                binding.Model, binding.ModelDigest, grant.Confirmation());
        }

        return binding;
    }

    internal static async Task<DelegatedReviewOrigin> CaptureAsync(AppDbContext db, ProjectId project,
        string sessionId, JobId decisionId, CancellationToken cancellation)
    {
        var session = await EfCollaborationStore.FindAsync(db, project, sessionId, cancellation);
        var (_, receipt) = await ReadDecisionAsync(db, session, decisionId, cancellation);
        var current = await EfCollaborationStore.CaptureAsync(db, project, session.RunId, cancellation);
        var delegation = await EfDelegationStore.LoadAsync(db, project, cancellation);
        return DelegatedReviewDispatch.Capture(session, current, delegation, decisionId.Value, receipt);
    }

    // Shared exact accepted decision evidence. Does not by itself authorize a review or repair.
    internal static async Task<(CollaborationDecisionBinding Binding, CommunicationReceipt Receipt)> ReadDecisionAsync(
        AppDbContext db, CollaborationSession session, JobId decisionId, CancellationToken cancellation,
        int? historicalRevision = null)
    {
        var project = session.ProjectId;
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == decisionId &&
            j.Kind == CollaborationDecisionService.JobKind, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (job.State is not (JobState.Running or JobState.Succeeded) || job.Attempt != 1 || job.MaxAttempts != 1)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var decision = EfCollaborationDecisionStore.ReadBinding(job, project);
        var revision = historicalRevision ?? session.Revision;
        if (revision < 1 || revision > session.Revision || decision.SessionId != session.Id || decision.SessionRevision != revision ||
            decision.SessionBindingSha256 != session.BindingSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var row = await db.AgentCommunications.SingleOrDefaultAsync(r => r.ProjectId == project &&
            r.SessionId == session.Id && r.MessageId == decision.Context.MessageId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var receipt = row.Receipt();
        var reference = CommunicationSubmission.ReferenceFor(session.Id, revision, decision.Context);
        if (receipt.Proposal.Context != decision.Context || receipt.SessionRevision != revision || row.CreatedUtc < job.CreatedUtc ||
            (receipt.Proposal.HostReason is null && !await db.InferenceLeases.AnyAsync(l => l.ProjectId == project && l.Id == row.LeaseId &&
                l.Role == AgentRole.TechnicalLead && l.ReferenceId == reference && l.State == InferenceLeaseState.ResponseAccepted &&
                l.Model == decision.Model && l.ModelDigest == decision.ModelDigest &&
                l.SourceSha256 == decision.Context.SourceSha256 && l.ResponseSha256 != null &&
                l.StartedUtc >= job.CreatedUtc, cancellation)))
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }

        return (decision, receipt);
    }
}
