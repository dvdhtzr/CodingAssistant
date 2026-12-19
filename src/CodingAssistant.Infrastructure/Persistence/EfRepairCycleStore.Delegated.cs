using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfRepairCycleStore
{
    private static async Task<DelegatedRepairGrantBinding> LineageGrantAsync(AppDbContext db,
        LineageRepairAuthorization authority, string sessionId, VerificationSource source, CancellationToken cancellation)
    {
        var root = authority.Approval().Scope.Root;
        if (sessionId == root.SessionId)
        {
            return root;
        }

        var session = await EfCollaborationStore.FindAsync(db, authority.ProjectId, sessionId, cancellation);
        var delegation = await EfDelegationStore.LoadAsync(db, authority.ProjectId, cancellation);
        var current = CollaborationBinding.Capture(source.State, source.LineageSha256, true, delegation);
        // This is a derived epoch scope, not another owner approval or persisted single-use grant.
        return DelegatedRepairGrantBinding.Preview(authority.Id, session, current, delegation, source.State, root.AllowedPaths);
    }

    private static async Task<DelegatedRepairOrigin> CaptureDelegatedAsync(AppDbContext db,
        DelegatedRepairGrantBinding binding, RepairProposal proposal, PinnedEvidence pinned, string[] paths,
        JobId decisionId, bool beforeAdmission, CancellationToken cancellation)
    {
        var session = await EfCollaborationStore.FindAsync(db, binding.Source.ProjectId, binding.SessionId, cancellation);
        session.RequireAwaitingDecision(binding.SessionRevision);
        var delegation = await EfDelegationStore.LoadAsync(db, binding.Source.ProjectId, cancellation);
        // After admission the exact inherited child is latest. RequireAsync already proves that
        // child identity, inherited fingerprint and parent lineage before reaching this pinned-parent path.
        var current = CollaborationBinding.Capture(pinned.Source.State, pinned.Source.LineageSha256,
            beforeAdmission ? pinned.Source.LatestSource : true, delegation);
        session.RequireCurrent(current);
        var (decision, receipt) = await DelegatedReviewEvidence.ReadDecisionAsync(db, session, decisionId, cancellation);
        var reviewer = Enum.Parse<AgentRole>(pinned.Snapshot.Origin);
        var latestReview = await EfLeadReviewStore.ForRole(db, binding.Source.ProjectId, reviewer)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellation);
        if (latestReview?.Id != pinned.Review.Id || receipt.CreatedUtc < pinned.Review.UpdatedUtc ||
            !await db.Jobs.AnyAsync(j => j.Id == pinned.Review.Id && j.ProjectId == binding.Source.ProjectId &&
                j.Kind == SourceReviewRoles.JobKind(reviewer) && j.State == JobState.Succeeded, cancellation) ||
            !await db.Jobs.AnyAsync(j => j.Id == decisionId && j.ProjectId == binding.Source.ProjectId &&
                j.State == JobState.Succeeded, cancellation) ||
            paths.Any(path => !pinned.Source.State.Sources.Any(f => f.Path == path &&
                f.LastWorkItemId == decision.Context.WorkItemId)))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var childEpoch = await db.LineageCoordinationEpochs.AnyAsync(e => e.ProjectId == binding.Source.ProjectId &&
            e.ChildSessionId == session.Id && e.AuthorizationId == binding.GrantId, cancellation);
        if (childEpoch != (decision.Continuation is not null))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (decision.Continuation is { } intent)
        {
            if (intent.AuthorizationId != binding.GrantId || intent.SessionId != session.Id ||
                intent.ProposalId != proposal.Id || intent.ProposalSha256 != proposal.SnapshotSha256 ||
                intent.TriageSha256 != proposal.TriageSha256 || intent.TriageRevision != proposal.Revision ||
                !intent.Paths.SequenceEqual(paths, StringComparer.Ordinal))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            await EfLineageContinuationStore.RequireAsync(db, session, intent, cancellation, pinnedParent: !beforeAdmission);
        }

        if (beforeAdmission)
        {
            // A decision made before a new independent report cannot authorize its classified proposal.
            var captured = await CollaborationDecisionEvidence.CaptureAsync(db, session, decision.Context.AssignmentSequence,
                decision.Context.MessageId, cancellation, decision.Continuation);
            if (captured.Context != decision.Context || Sha256Hex.Of(captured.EvidenceJson).Value != decision.EvidenceSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }

        if (proposal.Decisions().Any(d => d.Delegated is not null))
        {
            var plan = AdaptiveRemediationPlan.Build(session, current, pinned.Source.State, proposal);
            if (paths.Any(path => !plan.RepairCandidatePaths.Contains(path, StringComparer.Ordinal)))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }
        }

        // Reconstruct the admission digest for the same consumed job at completion; the actual
        // consumed/unrevoked state is independently verified by RequireConsumed in RequireAsync.
        var admission = binding.RequireAdmission(binding.Digest(), 0, session, current, delegation,
            pinned.Source.State, receipt, proposal, paths);
        return new(binding.GrantId, binding.Digest(), binding.SessionId, binding.SessionRevision, decisionId.Value, admission);
    }
}
