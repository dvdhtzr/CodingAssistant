using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.CoordinationWorkflows;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfCoordinationPlanningLifecycleStore
{
    public Task<CoordinationPlanningGrantView> PreviewSourceGrantAsync(ProjectId project, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset expiresUtc, CancellationToken cancellation) =>
        PreviewCoreAsync(project, CoordinationPhase.SourceAndReview, pins, expiresUtc, cancellation);

    public Task<CoordinationPlanningGrantView> ApproveSourceGrantAsync(ProjectId project, CoordinationGrantDecision decision,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation) =>
        ApproveCoreAsync(project, CoordinationPhase.SourceAndReview, decision, pins, cancellation);

    public Task<CoordinationPlanningGrantView?> ReadSourceGrantAsync(ProjectId project, CancellationToken cancellation) =>
        ReadCoreAsync(project, CoordinationPhase.SourceAndReview, cancellation);

    public Task<IReadOnlyList<JobId>> RevokeSourceGrantAsync(ProjectId project, CoordinationGrantDecision decision,
        CancellationToken cancellation) => RevokeCoreAsync(project, CoordinationPhase.SourceAndReview, decision, cancellation);

    public Task<IReadOnlyList<JobId>> InterruptSourceAsync(ProjectId project, string grantId, int revision, string grantSha256,
        CoordinationStopReason reason, CancellationToken cancellation) =>
        InterruptCoreAsync(project, CoordinationPhase.SourceAndReview, grantId, revision, grantSha256, reason, cancellation);

    public async Task<CoordinationSourceWakeIdentity?> IdentifyWakeAsync(JobContext completed, CancellationToken cancellation)
    {
        if (completed.ProjectId is not { } project)
        {
            return null;
        }

        await using var context = await Contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var intent = await context.CoordinationIntents.SingleOrDefaultAsync(i => i.ProjectId == project &&
            i.JobId == completed.Id.Value, cancellation);
        if (intent is null)
        {
            return null;
        }

        var grant = await ExactAsync(context, project, intent.GrantId, cancellation, CoordinationPhase.SourceAndReview);
        _ = intent.Binding(grant);
        var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == completed.Id && j.ProjectId == project, cancellation);
        if (job is null || job.State != JobState.Succeeded || job.Attempt != 1 || job.Attempt != completed.Attempt ||
            job.Kind != completed.Kind || job.PayloadJson != completed.PayloadJson || job.BindingSha256 != completed.BindingSha256 ||
            intent.State != CoordinationIntentState.Succeeded)
        {
            return null; // A caller's success hint is not itself a successor.
        }

        return new(project, grant.Id, grant.Revision, grant.BindingSha256, grant.State, grant.ExpiresUtc);
    }

    public async Task<CoordinationWakeResult> AdvanceSourceAsync(CoordinationSourceWakeIdentity identity,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation)
    {
        await using var context = await Contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var project = identity.ProjectId;
        var grant = await ExactAsync(context, project, identity.GrantId, cancellation, CoordinationPhase.SourceAndReview);
        if (grant.Revision != identity.Revision || grant.BindingSha256 != identity.GrantSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (grant.State != CoordinationGrantState.Approved)
        {
            return new("NoApprovedGrant");
        }

        var now = Clock.GetUtcNow();
        var history = await HistoryAsync(context, grant, cancellation);
        if (now >= grant.ExpiresUtc)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (!grant.RequireApproved(identity.Revision, identity.GrantSha256, now).Models.SequenceEqual(pins))
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        if (history.Count == 0)
        {
            // No job reservation occurs without the separate exact source confirmation.
            _ = await EfEngineeringStore.PrepareCoordinatedSourceAsync(context, project, grant.Id, grant.Revision,
                grant.BindingSha256, pins, now, cancellation);
            return new("AwaitingSourceConfirmation");
        }

        var seen = new HashSet<CoordinationOperation>();
        var operations = CoordinationOperations.For(CoordinationPhase.SourceAndReview);
        foreach (var intent in history.OrderBy(i => i.Operation))
        {
            var binding = intent.Binding(grant);
            var kind = intent.Operation switch
            {
                CoordinationOperation.AdmitInitialSource => EngineeringService.JobKind,
                CoordinationOperation.LeadReview => SourceReviewRoles.JobKind(AgentRole.LeadSoftwareEngineer),
                CoordinationOperation.QaReview => SourceReviewRoles.JobKind(AgentRole.QaEngineer),
                CoordinationOperation.PrepareLeadRepairProposal or CoordinationOperation.PrepareQaRepairProposal =>
                    CoordinationRepairJob.JobKind,
                _ => throw new DomainException(ErrorCode.DelegationNotAuthorized),
            };
            if (!seen.Add(intent.Operation) ||
                operations.TakeWhile(o => o != intent.Operation).Take(3).Any(o => !seen.Contains(o)))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(intent.JobId) &&
                j.ProjectId == project, cancellation);
            if (job is null || job.Kind != kind || job.MaxAttempts != 1 || job.BindingSha256 != binding.InputSha256)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            if ((intent.State == CoordinationIntentState.Reserved &&
                job.State is JobState.Queued or JobState.Admitted or JobState.Running) ||
                (intent.State == CoordinationIntentState.Succeeded && job.State == JobState.Running))
            {
                return new("Pending", job.Id, false); // Never re-notify a retained reservation.
            }

            if (job.State != JobState.Succeeded || job.Attempt != 1 || intent.State != CoordinationIntentState.Succeeded ||
                !Sha256Hex.IsValid(intent.ResultSha256))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var request = new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256);
            switch (intent.Operation)
            {
                case CoordinationOperation.AdmitInitialSource:
                    await EfCoordinationSourceExecutionStore.RequireTerminalReceiptAsync(context, request, pins,
                        intent.ResultSha256!, now, cancellation);
                    break;
                case CoordinationOperation.LeadReview:
                case CoordinationOperation.QaReview:
                    await EfLeadReviewStore.RequireLeadTerminalReceiptAsync(context, request, pins,
                        intent.ResultSha256!, now, cancellation);
                    break;
                default:
                    // The shared proposal selector rechecks every retained proposal receipt
                    // and the complete review chain before reserving or closing.
                    break;
            }
        }

        await RequireIdleAsync(context, project, cancellation);
        CoordinationWakeResult result;
        if (!seen.Contains(CoordinationOperation.LeadReview) || !seen.Contains(CoordinationOperation.QaReview))
        {
            var role = !seen.Contains(CoordinationOperation.LeadReview) ? AgentRole.LeadSoftwareEngineer : AgentRole.QaEngineer;
            var reservation = await EfLeadReviewStore.ReserveReviewAsync(context, project, grant.Id, grant.Revision,
                grant.BindingSha256, pins, now, role, cancellation);
            result = new("Reserved", reservation.JobId, reservation.Created);
        }
        else
        {
            var reservation = await EfRepairProposalStore.ReserveNextCoreAsync(context, project, grant.Id, grant.Revision,
                grant.BindingSha256, pins, now, cancellation);
            result = new(reservation.Disposition, reservation.JobId, reservation.Created);
        }

        await transaction.CommitAsync(cancellation);
        return result;
    }

    // A periodic stop-only sweep: no polling dispatch, no recovery or retry.
    public async Task<CoordinationExpiryResult> ExpireDueAsync(CancellationToken cancellation)
    {
        await using var context = await Contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var now = Clock.GetUtcNow();
        // SQLite DateTimeOffset ordering is not assumed; the bounded active rows
        // are filtered in memory rather than relying on provider-specific comparison.
        var active = await context.CoordinationGrants.Where(g => g.State == CoordinationGrantState.Proposed ||
            g.State == CoordinationGrantState.Approved).ToListAsync(cancellation);
        var jobs = new List<JobId>();
        var projects = new HashSet<ProjectId>();
        foreach (var grant in active.Where(g => g.ExpiresUtc <= now))
        {
            var history = await HistoryAsync(context, grant, cancellation);
            await StopAndFenceAsync(context, grant, history, CoordinationStopReason.Expired, now, cancellation);
            jobs.AddRange(history.Select(i => JobId.Parse(i.JobId)));
            projects.Add(grant.ProjectId);
        }

        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return new(projects.ToArray(), jobs.Distinct().ToArray());
    }

    public async Task<CoordinationReconciliation> ReconcileAsync(ProjectId project, CoordinationPhase phase, string grantId,
        CancellationToken cancellation)
    {
        await using var context = await Contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var grant = await ExactAsync(context, project, grantId, cancellation, phase);
        var history = await HistoryAsync(context, grant, cancellation);
        var view = View(grant, history);
        var entries = new List<CoordinationReconciliationEntry>();
        foreach (var item in history.OrderBy(i => i.Operation))
        {
            var binding = item.Binding(grant);
            var job = await context.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project &&
                j.Id == JobId.Parse(item.JobId), cancellation);
            var expectedKind = item.Operation switch
            {
                CoordinationOperation.AdmitInitialSource => "CoordinationSourceCompleted",
                CoordinationOperation.LeadReview => "CoordinationLeadReviewCompleted",
                CoordinationOperation.QaReview => "CoordinationQaReviewCompleted",
                CoordinationOperation.PrepareLeadRepairProposal or CoordinationOperation.PrepareQaRepairProposal =>
                    "CoordinationRepairProposalPrepared",
                _ => "CoordinationArtifactCommitted",
            };
            var receiptPresent = item.State == CoordinationIntentState.Succeeded &&
                await context.ActivityEvents.CountAsync(e => e.ProjectId == project &&
                    e.Kind == expectedKind && e.ReferenceType == "CoordinationIntent" &&
                    e.ReferenceId == item.Id && e.Actor == CodingAssistant.Domain.Activity.ActivityActor.Host &&
                    e.Origin == CodingAssistant.Domain.Activity.ActivityOrigin.HostObservation, cancellation) == 1;
            var exactPair = item.State == CoordinationIntentState.Succeeded && job is { State: JobState.Succeeded, Attempt: 1 };
            if (exactPair && job is not null)
            {
                var request = new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256);
                if (grant.Phase == CoordinationPhase.Planning)
                {
                    var input = request.Payload<CoordinationPlanningJob>();
                    exactPair = job.Kind == CoordinationPlanningJob.JobKind && input.GrantId == grant.Id &&
                        input.GrantRevision == grant.Revision && input.GrantSha256 == grant.BindingSha256 &&
                        input.Input.Operation == item.Operation && input.Input.Digest() == binding.InputSha256 &&
                        job.BindingSha256 == input.Digest();
                }
                else
                {
                    exactPair = job.BindingSha256 == binding.InputSha256;
                }
            }
            entries.Add(new(view.Operations.Single(o => o.Id == item.Id), job?.State.ToString(), job?.Attempt,
                job?.BindingSha256, exactPair, receiptPresent));
        }

        // No save, no scheduling, no requalification and no permission to replay.
        return new(view, entries);
    }

    public async Task FenceCancellationAsync(JobId id, CancellationToken cancellation)
    {
        await using var context = await Contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var intent = await context.CoordinationIntents.SingleOrDefaultAsync(i => i.JobId == id.Value, cancellation);
        if (intent is null)
        {
            return;
        }

        var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == id && j.ProjectId == intent.ProjectId, cancellation);
        if (job is null || job.State is not (JobState.Queued or JobState.Admitted or JobState.Running))
        {
            return; // Cancelling a completed predecessor must not stop another operation.
        }

        var grant = await context.CoordinationGrants.SingleAsync(g => g.ProjectId == intent.ProjectId &&
            g.Id == intent.GrantId, cancellation);
        _ = intent.Binding(grant);
        if (grant.State != CoordinationGrantState.Approved)
        {
            return;
        }

        var now = Clock.GetUtcNow();
        var history = await HistoryAsync(context, grant, cancellation);
        await StopAndFenceAsync(context, grant, history, now >= grant.ExpiresUtc ? CoordinationStopReason.Expired :
            CoordinationStopReason.FailedPredecessor, now, cancellation);
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
    }
}
