using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EfLineageContinuationStore(IDbContextFactory<AppDbContext> contexts) : ILineageContinuationStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<LineageContinuationIntent?> PrepareAsync(ProjectId project, JobId predecessor, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == predecessor, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        if (job.Kind != DelegatedTriageService.JobKind)
        {
            return null;
        }

        if (job.State != JobState.Succeeded || job.Attempt != 1 || job.MaxAttempts != 1 ||
            job.BindingSha256 != Sha256Hex.Of(job.PayloadJson).Value)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var triage = JsonSerializer.Deserialize<DelegatedTriageJob>(job.PayloadJson, Json)
            ?? throw new DomainException(ErrorCode.SourceChanged);
        if (triage.Binding.Source.ProjectId != project)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (!await db.LineageCoordinationEpochs.AnyAsync(e => e.ProjectId == project &&
            e.ChildSessionId == triage.Binding.SessionId, cancellation))
        {
            return null;
        }

        var proposal = await EfRepairProposalStore.FindAsync(db, project, triage.Binding.ProposalId, cancellation);
        await EfDelegatedTriageStore.RequireReceiptsAsync(db, proposal, cancellation);
        if (!proposal.Decisions().Any(d => d.Delegated is { } receipt && receipt.JobId == predecessor.Value && receipt.Binding == triage.Binding))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var session = await EfCollaborationStore.FindAsync(db, project, triage.Binding.SessionId, cancellation);
        var result = await CaptureAsync(db, session, cancellation);
        await transaction.CommitAsync(cancellation);
        return result;
    }

    public async Task<DelegatedRepairRequest?> ReadDecisionAsync(ProjectId project, JobId decision, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == decision &&
            j.Kind == CollaborationDecisionService.JobKind, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        var binding = EfCollaborationDecisionStore.ReadBinding(job, project);
        if (binding.Continuation is not { } intent)
        {
            return null;
        }

        var session = await EfCollaborationStore.FindAsync(db, project, binding.SessionId, cancellation);
        await RequireAsync(db, session, intent, cancellation);
        if (job.State != JobState.Succeeded)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var (_, receipt) = await DelegatedReviewEvidence.ReadDecisionAsync(db, session, decision, cancellation);
        if (receipt.Proposal.To != AgentRole.SoftwareEngineer || receipt.Proposal.Draft.Kind != "RepairRequested")
        {
            return null;
        }

        await transaction.CommitAsync(cancellation);
        return new(intent.AuthorizationId, intent.AuthorizationSha256, decision.Value, intent.ProposalId,
            intent.ProposalSha256, intent.TriageSha256, intent.TriageRevision, intent.Paths, true);
    }

    internal static async Task<LineageContinuationView> ViewAsync(AppDbContext db, CollaborationSession session,
        LineageChildInvestigationView investigation, CancellationToken cancellation)
    {
        if (investigation.State != "ScopedRepairCandidate")
        {
            return new(investigation.State, investigation.Reason, null, null);
        }

        var intent = await CaptureAsync(db, session, cancellation);
        if (intent is null)
        {
            return new("Escalated", "SingleExactProposalAndAssignmentRequired", null, null);
        }

        var rows = await db.Jobs.Where(j => j.ProjectId == session.ProjectId &&
            j.Kind == CollaborationDecisionService.JobKind && j.PayloadJson.Contains(session.Id)).ToListAsync(cancellation);
        var matches = rows.Select(j => (Job: j, Binding: EfCollaborationDecisionStore.ReadBinding(j, session.ProjectId)))
            .Where(e => e.Binding.SessionId == session.Id && e.Binding.Continuation is not null).ToArray();
        if (matches.Length == 0)
        {
            return new("Eligible", null, intent.Digest(), null);
        }

        if (matches.Length != 1 || matches[0].Binding.Continuation!.Digest() != intent.Digest())
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var job = matches[0].Job;
        if (job.State is JobState.Queued or JobState.Admitted or JobState.Running)
        {
            return new("DecisionInFlight", null, intent.Digest(), job.Id.Value);
        }

        if (job.State != JobState.Succeeded)
        {
            return new("Escalated", job.ErrorCode ?? job.State.ToString(), intent.Digest(), job.Id.Value);
        }

        var (_, receipt) = await DelegatedReviewEvidence.ReadDecisionAsync(db, session, job.Id, cancellation);
        return receipt.Proposal.To == AgentRole.SoftwareEngineer && receipt.Proposal.Draft.Kind == "RepairRequested"
            ? new("DecisionAccepted", null, intent.Digest(), job.Id.Value)
            : new("Escalated", "TechnicalLeadDeclinedRepair", intent.Digest(), job.Id.Value);
    }

    internal static async Task RequireAsync(AppDbContext db, CollaborationSession session, LineageContinuationIntent intent,
        CancellationToken cancellation, bool pinnedParent = false)
    {
        var captured = await CaptureAsync(db, session, cancellation, pinnedParent);
        if (captured is null || captured.Digest() != intent.Digest())
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    internal static async Task<LineageContinuationIntent?> CaptureAsync(AppDbContext db, CollaborationSession session,
        CancellationToken cancellation, bool pinnedParent = false)
    {
        var epoch = await db.LineageCoordinationEpochs.SingleOrDefaultAsync(e => e.ProjectId == session.ProjectId &&
            e.ChildSessionId == session.Id, cancellation);
        if (epoch is null)
        {
            return null;
        }

        var authority = await EfLineageRepairStore.FindAsync(db, session.ProjectId, epoch.AuthorizationId, cancellation);
        authority.RequireActive();
        session.RequireAwaitingDecision(1);
        await LineageRepairEvidence.RequireRootAsync(db, authority, cancellation);
        var approval = authority.Approval();
        var cycles = await LineageRepairEvidence.ReadCyclesAsync(db, authority, cancellation);
        if (cycles.Count != epoch.Admission + (pinnedParent ? 1 : 0))
        {
            return null;
        }

        var prefix = cycles.Take(epoch.Admission).ToArray();
        var epochs = await db.LineageCoordinationEpochs.Where(e => e.ProjectId == session.ProjectId &&
            e.AuthorizationId == authority.Id).OrderBy(e => e.Admission).Take(9).ToListAsync(cancellation);
        await LineageCoordinationEpochStore.RequireChainAsync(db, authority, epochs, prefix, cancellation);
        var convergence = LineageConvergence.Evaluate(approval.Scope, approval.Scope.Digest(), approval.InitialConcerns, prefix);
        var handoff = epoch.Receipt();
        if (epochs.Count != epoch.Admission || handoff.Child != session.Binding() || convergence.Current != handoff.Child ||
            convergence.State != "Ready" || convergence.NextStrategy is null)
        {
            return null;
        }

        var reviews = await EfLineageChildReviewStore.ViewsAsync(db, session.ProjectId, session.Id, cancellation);
        var investigation = await EfLineageChildInvestigationStore.ViewAsync(db, authority, handoff, reviews, cancellation, pinnedParent);
        if (investigation.State != "ScopedRepairCandidate")
        {
            return null;
        }

        // The existing recheck protocol handles exactly one review proposal. Fail closed unless one freshly
        // classified proposal covers every still-open stable concern, with no competing repair action in
        // the other report. Do not silently replace a concern merely because its excerpt or wording changed.
        var paths = convergence.OpenConcerns.Select(c => c.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var selected = investigation.Plans.Where(p => p.Plan.Actions.Any(a => a.Kind == "ScopedRepair")).ToArray();
        if (selected.Length != 1 || paths.Length == 0 || !investigation.RepairCandidatePaths.SequenceEqual(paths, StringComparer.Ordinal))
        {
            return null;
        }

        var plan = selected[0];
        var proposal = await EfRepairProposalStore.FindAsync(db, session.ProjectId, plan.Plan.ProposalId, cancellation);
        var concerns = EfRepairRecoveryStore.ClassifiedBlocking(proposal);
        if (!concerns.Keys.Order(StringComparer.Ordinal).SequenceEqual(convergence.OpenConcerns.Select(c => c.Id).Order(StringComparer.Ordinal),
            StringComparer.Ordinal) || !plan.Plan.RepairCandidatePaths.SequenceEqual(paths, StringComparer.Ordinal))
        {
            return null;
        }

        var source = await EfEngineeringVerificationReader.ReadAsync(db, session.ProjectId, session.RunId, cancellation);
        if ((!source.LatestSource && !pinnedParent) || !source.State.HasReviewableSource ||
            source.LineageSha256 != session.LineageSha256 || source.State.SourceFingerprint() != session.SourceSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var workItems = source.State.Sources.Where(f => paths.Contains(f.Path, StringComparer.Ordinal))
            .Select(f => f.LastWorkItemId).Distinct(StringComparer.Ordinal).ToArray();
        if (workItems.Length != 1 || !source.State.Tasks.Any(t => t.WorkItemId == workItems[0] && t.Status == EngineeringTaskStatus.Completed))
        {
            return null;
        }

        var rootRun = approval.Scope.Root.Source.RunId;
        var assignment = await db.EngineeringMessages.Where(m => m.ProjectId == session.ProjectId && m.RunId == rootRun &&
            m.WorkItemId == workItems[0] && m.Kind == EngineeringMessageKind.TaskAssignment && m.From == AgentRole.TechnicalLead &&
            m.To == AgentRole.SoftwareEngineer && m.PlanSha256 == session.PlanSha256 &&
            m.PlanRevision == source.State.Run.PlanRevision && m.SpecificationVersion == source.State.Run.SpecificationVersion &&
            m.SpecificationSha256 == source.State.Run.SpecificationSha256 && m.ArchitectureSha256 == source.State.Run.ArchitectureSha256)
            .OrderByDescending(m => m.Sequence).FirstOrDefaultAsync(cancellation);
        if (assignment is null)
        {
            return null;
        }

        var delegation = await EfDelegationStore.LoadAsync(db, session.ProjectId, cancellation);
        delegation.Authorize(AgentRole.TechnicalLead, DelegatedOperation.RequestRepair, session.PolicyRevision, session.PolicySha256);
        delegation.Authorize(AgentRole.SoftwareEngineer, DelegatedOperation.WriteSource, session.PolicyRevision, session.PolicySha256);
        var investigationHash = CanonicalJson.Hash(new
        {
            reviews,
            plans = investigation.Plans.Select(p => p.BindingSha256).ToArray(),
            concerns = convergence.OpenConcerns,
            assignment.SourceSha256,
        }).Value;
        return new(authority.Id, authority.ApprovalSha256, epoch.Admission + 1, handoff.Digest(), session.Id, session.Revision,
            session.BindingSha256, proposal.Id, proposal.SnapshotSha256, proposal.TriageSha256, proposal.Revision,
            investigationHash, rootRun, assignment.Sequence, assignment.WorkItemId, convergence.NextStrategy, paths);
    }
}
