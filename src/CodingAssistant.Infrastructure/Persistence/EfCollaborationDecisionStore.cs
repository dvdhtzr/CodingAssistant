using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>The existing durable jobs table owns decision admissions. No model content is saved in a job.
/// Admission and publication share the same exact session and evidence reconstruction.</summary>
internal sealed class EfCollaborationDecisionStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock) : ICollaborationDecisionStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<CollaborationDecisionAdmission> AdmitAsync(ProjectId project, string sessionId,
        StartCollaborationDecisionRequest request, string model, string digest, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var session = await EfCollaborationStore.FindAsync(db, project, sessionId, cancellation);
        session.RequireAwaitingDecision(request.ExpectedRevision);
        if (request.BindingSha256 != session.BindingSha256)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var id = HexId.Require(request.RequestId);
        var history = await HistoryAsync(db, project, cancellation);
        var prior = history.SingleOrDefault(entry => entry.Binding.Context.MessageId == id);
        if (prior is not null)
        {
            if (prior.Binding.SessionId != sessionId || prior.Binding.SessionRevision != request.ExpectedRevision ||
                prior.Binding.SessionBindingSha256 != request.BindingSha256 ||
                prior.Binding.Context.AssignmentSequence != request.AssignmentSequence)
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            // Do not silently re-invoke an interrupted, failed or completed decision.
            // Current authority is still required for replay of an admission.
            session.RequireCurrent(await EfCollaborationStore.CaptureAsync(db, project, session.RunId, cancellation));
            await transaction.CommitAsync(cancellation);
            return new(prior.Job.Id, false);
        }

        if (history.Count >= CollaborationDecisionService.MaxDecisionsPerProject ||
            history.Count(entry => entry.Binding.SessionId == sessionId) >= CollaborationDecisionService.MaxDecisionsPerSession)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        if (history.Any(entry => entry.Job.State is JobState.Queued or JobState.Admitted or JobState.Running) ||
            await db.Jobs.AnyAsync(j => j.ProjectId == project && j.Kind == DelegatedTriageService.JobKind &&
                (j.State == JobState.Queued || j.State == JobState.Admitted || j.State == JobState.Running), cancellation))
        {
            throw new DomainException(ErrorCode.BuildBusy);
        }

        if (await db.AgentCommunications.AnyAsync(row => row.ProjectId == project && row.MessageId == id, cancellation))
        {
            throw new DomainException(ErrorCode.IdempotencyConflict);
        }

        var continuation = await EfLineageContinuationStore.CaptureAsync(db, session, cancellation);
        if (continuation is null || continuation.RequestId() != id)
        {
            continuation = null;
        }
        else if (continuation.AssignmentSequence != request.AssignmentSequence || history.Any(e =>
            e.Binding.SessionId == sessionId && e.Binding.Continuation is not null))
        {
            throw new DomainException(ErrorCode.IdempotencyConflict);
        }

        var captured = await CollaborationDecisionEvidence.CaptureAsync(db, session, request.AssignmentSequence, id, cancellation, continuation);
        var binding = new CollaborationDecisionBinding(session.Id, session.Revision, session.BindingSha256,
            captured.Context, ModelName.Require(model), Sha256Hex.Parse(digest).Value, Sha256Hex.Of(captured.EvidenceJson).Value, continuation);
        var payload = JsonSerializer.Serialize(binding, Json);
        var now = clock.GetUtcNow();
        var job = Job.Create(CollaborationDecisionService.JobKind, project, payload, Sha256Hex.Of(payload), 1, now);
        db.Jobs.Add(job);
        db.ActivityEvents.Add(ActivityEvent.Create(project, "JobQueued", now, new ActivityDetails(
            ReferenceType: "Job", ReferenceId: job.Id.Value,
            PayloadJson: JsonSerializer.Serialize(new { kind = job.Kind, attempt = job.Attempt }))));
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return new(job.Id, true);
    }

    public async Task<TechnicalLeadCommunicationRequest> RequireAsync(JobContext job, bool running, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var request = await RequireCurrentAsync(db, job, running, cancellation);
        await transaction.CommitAsync(cancellation);
        return request;
    }

    internal static async Task<TechnicalLeadCommunicationRequest> RequireCurrentAsync(AppDbContext db, JobContext work,
        bool running, CancellationToken cancellation)
    {
        var project = work.ProjectId ?? throw new DomainException(ErrorCode.InvalidInput);
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == work.Id &&
            j.Kind == CollaborationDecisionService.JobKind, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (work.Kind != job.Kind || work.PayloadJson != job.PayloadJson || work.BindingSha256 != job.BindingSha256 ||
            job.State != (running ? JobState.Running : JobState.Queued) || job.Attempt != work.Attempt ||
            job.Attempt != (running ? 1 : 0) || job.MaxAttempts != 1)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var binding = ReadBinding(job, project);
        var session = await EfCollaborationStore.FindAsync(db, project, binding.SessionId, cancellation);
        session.RequireAwaitingDecision(binding.SessionRevision);
        if (session.BindingSha256 != binding.SessionBindingSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (binding.Continuation is { } intent)
        {
            await EfLineageContinuationStore.RequireAsync(db, session, intent, cancellation);
        }

        var captured = await CollaborationDecisionEvidence.CaptureAsync(db, session, binding.Context.AssignmentSequence,
            binding.Context.MessageId, cancellation, binding.Continuation);
        if (captured.Context != binding.Context || Sha256Hex.Of(captured.EvidenceJson).Value != binding.EvidenceSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return new(session.Id, session.Revision, binding.Context, binding.Model, binding.ModelDigest, captured.EvidenceJson)
        {
            HostSteps = captured.HostSteps,
            OnlyStep = captured.OnlyStep,
        };
    }

    public async Task<IReadOnlyList<CollaborationDecisionView>> ListAsync(ProjectId project, string sessionId, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        _ = await EfCollaborationStore.FindAsync(db, project, sessionId, cancellation);
        var history = (await HistoryAsync(db, project, cancellation)).Where(entry => entry.Binding.SessionId == sessionId);
        var views = new List<CollaborationDecisionView>();
        var dispatched = await EfDelegatedReviewStore.HistoryAsync(db, project, sessionId, cancellation);
        foreach (var entry in history)
        {
            var binding = entry.Binding;
            var message = await db.AgentCommunications.SingleOrDefaultAsync(row => row.ProjectId == project &&
                row.MessageId == binding.Context.MessageId, cancellation);
            var dispatchState = "NotRequested";
            string? reviewId = null;
            if (message is not null)
            {
                var receipt = message.Receipt();
                var reference = CommunicationSubmission.ReferenceFor(sessionId, binding.SessionRevision, binding.Context);
                if (receipt.Proposal.Context != binding.Context || receipt.SessionId != sessionId ||
                    receipt.SessionRevision != binding.SessionRevision ||
                    (receipt.Proposal.HostReason is null && !await db.InferenceLeases.AnyAsync(lease => lease.ProjectId == project && lease.Id == message.LeaseId &&
                        lease.Role == AgentRole.TechnicalLead && lease.ReferenceId == reference &&
                        lease.Model == binding.Model && lease.ModelDigest == binding.ModelDigest &&
                        lease.SourceSha256 == binding.Context.SourceSha256 && lease.ResponseSha256 != null &&
                        lease.State == InferenceLeaseState.ResponseAccepted && lease.StartedUtc >= entry.Job.CreatedUtc, cancellation)))
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                if (DelegatedReviewDispatch.Target(receipt.Proposal) is { } target)
                {
                    dispatchState = "NotAdmitted";
                    var linked = dispatched.SingleOrDefault(r => r.Origin.DecisionJobId == entry.Job.Id.Value);
                    if (linked is not null)
                    {
                        if (linked.Origin.MessageSequence != receipt.Sequence || linked.Origin.MessageId != binding.Context.MessageId ||
                            linked.Origin.Reviewer != target || linked.Origin.LeaseId != receipt.LeaseId ||
                            linked.Origin.ProposalSha256 != message.ProposalSha256)
                        {
                            throw new DomainException(ErrorCode.SourceChanged);
                        }

                        dispatchState = "ReviewAdmitted";
                        reviewId = linked.Job.Id.Value;
                    }
                }
            }

            views.Add(new(entry.Job.Id.Value, sessionId, binding.SessionRevision, binding.Context.MessageId,
                binding.Context.AssignmentSequence, entry.Job.State.ToString(), entry.Job.ErrorCode,
                message?.Sequence, entry.Job.CreatedUtc, entry.Job.UpdatedUtc, dispatchState, reviewId,
                message?.Receipt().Proposal.HostReason));
        }

        await transaction.CommitAsync(cancellation);
        return views;
    }

    public async Task<IReadOnlyList<JobId>> PendingAsync(ProjectId project, string sessionId, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        _ = await EfCollaborationStore.FindAsync(db, project, sessionId, cancellation);
        return (await HistoryAsync(db, project, cancellation))
            .Where(entry => entry.Binding.SessionId == sessionId &&
                entry.Job.State is JobState.Queued or JobState.Admitted or JobState.Running)
            .Select(entry => entry.Job.Id).ToArray();
    }

    private sealed record Entry(Job Job, CollaborationDecisionBinding Binding);

    private static async Task<IReadOnlyList<Entry>> HistoryAsync(AppDbContext db, ProjectId project, CancellationToken cancellation)
    {
        var rows = await db.Jobs.AsNoTracking().Where(job => job.ProjectId == project &&
            job.Kind == CollaborationDecisionService.JobKind).OrderBy(job => job.CreatedUtc).ThenBy(job => job.Id)
            .Take(CollaborationDecisionService.MaxDecisionsPerProject + 1).ToListAsync(cancellation);
        if (rows.Count > CollaborationDecisionService.MaxDecisionsPerProject)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        return rows.Select(row => new Entry(row, ReadBinding(row, project))).ToArray();
    }

    internal static CollaborationDecisionBinding ReadBinding(Job job, ProjectId project)
    {
        if (Sha256Hex.Of(job.PayloadJson).Value != job.BindingSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var binding = JsonSerializer.Deserialize<CollaborationDecisionBinding>(job.PayloadJson, Json)
            ?? throw new DomainException(ErrorCode.InvalidInput);
        if (binding.Context.ProjectId != project || binding.Context.From != AgentRole.TechnicalLead ||
            !HexId.IsValid(binding.SessionId) || binding.SessionRevision < 1 ||
            !Sha256Hex.IsValid(binding.SessionBindingSha256) || !Sha256Hex.IsValid(binding.EvidenceSha256) ||
            !ModelName.IsValidLocal(binding.Model) || !Sha256Hex.IsValid(binding.ModelDigest))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (binding.Continuation is { } intent && (intent.SessionId != binding.SessionId ||
            intent.SessionRevision != binding.SessionRevision || intent.SessionBindingSha256 != binding.SessionBindingSha256 ||
            intent.AssignmentSequence != binding.Context.AssignmentSequence || intent.WorkItemId != binding.Context.WorkItemId ||
            intent.RequestId() != binding.Context.MessageId || intent.Admission is < 2 or > 8 ||
            !HexId.IsValid(intent.AuthorizationId) || !HexId.IsValid(intent.AssignmentRunId) ||
            !Sha256Hex.IsValid(intent.AuthorizationSha256) || !Sha256Hex.IsValid(intent.HandoffSha256) ||
            !Sha256Hex.IsValid(intent.InvestigationSha256) || intent.Paths is not { Count: >= 1 and <= 3 }))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return binding;
    }
}
