using System.Text.Json;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.CoordinationWorkflows;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Close the grant in the same durable transaction as an unsuccessful coordinated job.
/// A committed artifact is retained even if the later runner outcome becomes uncertain.</summary>
internal static class EfCoordinationJobOutcome
{
    public static async Task ApplyAsync(AppDbContext context, Job job, CancellationToken cancellation)
    {
        var sourceReview = job.Kind is "review.lead" or "review.qa";
        if ((job.Kind != CoordinationPlanningJob.JobKind && job.Kind != CoordinationRepairJob.JobKind &&
            job.Kind != EngineeringService.JobKind && !sourceReview) ||
            job.State is not (JobState.Failed or JobState.Cancelled or JobState.Interrupted or JobState.Succeeded))
        {
            return;
        }

        var intent = await context.CoordinationIntents.SingleOrDefaultAsync(i => i.JobId == job.Id.Value, cancellation);
        if (intent is null)
        {
            // A job created through the generic queue has no coordinated authority.
            return;
        }

        var grant = await context.CoordinationGrants.SingleAsync(g => g.ProjectId == intent.ProjectId &&
            g.Id == intent.GrantId, cancellation);
        var binding = intent.Binding(grant);
        if (job.ProjectId != grant.ProjectId)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var adopted = job.Kind switch
        {
            EngineeringService.JobKind => await SettleSourceAsync(context, job, grant, intent, binding, cancellation),
            CoordinationRepairJob.JobKind => await SettleRepairProposalAsync(context, job, grant, intent, binding, cancellation),
            CoordinationPlanningJob.JobKind => await SettlePlanningAsync(context, job, grant, intent, cancellation),
            _ => await SettleReviewAsync(context, job, grant, intent, binding, cancellation),
        };
        if (adopted || grant.State != CoordinationGrantState.Approved)
        {
            return;
        }

        var reason = job.State == JobState.Succeeded || intent.State == CoordinationIntentState.Succeeded
            ? CoordinationStopReason.UncertainOutcome : CoordinationStopReason.FailedPredecessor;
        var history = await context.CoordinationIntents.Where(i => i.ProjectId == grant.ProjectId &&
            i.GrantId == grant.Id).ToListAsync(cancellation);
        await EfCoordinationPlanningLifecycleStore.StopAndFenceAsync(context, grant, history,
            job.UpdatedUtc >= grant.ExpiresUtc ? CoordinationStopReason.Expired : reason, job.UpdatedUtc, cancellation);
    }

    private static bool MayAdopt(Job job, CoordinationGrant grant, CoordinationIntent intent) =>
        job.State == JobState.Succeeded && intent.State == CoordinationIntentState.Succeeded &&
        grant.State == CoordinationGrantState.Approved;

    private static JobContext Context(Job job) =>
        new(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256);

    // Each method below returns true when the job's result was proved and stays available to the next step.
    // False means the caller closes the grant.

    private static async Task<bool> SettleSourceAsync(AppDbContext context, Job job, CoordinationGrant grant,
        CoordinationIntent intent, CoordinationIntentBinding binding, CancellationToken cancellation)
    {
        // Only the exact attached source run may contribute a terminal result.
        // A successful job without its committed receipt still stops uncertain.
        var payload = JsonSerializer.Deserialize<EngineeringRunJob>(job.PayloadJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (grant.Phase != CoordinationPhase.SourceAndReview ||
            intent.Operation != CoordinationOperation.AdmitInitialSource ||
            payload is null || payload.ProjectId != grant.ProjectId.Value ||
            !Sha256Hex.IsValid(payload.CoordinationAdmissionSha256) ||
            payload.CoordinationAdmissionSha256 != binding.SourceAdmissionSha256 ||
            job.BindingSha256 != binding.InputSha256 || payload.KnowledgeGrant is not null ||
            payload.KnowledgePreviousRunId is not null || payload.BoundedAdmissionSha256 is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var state = await EfEngineeringStore.LoadAsync(context, grant.ProjectId,
            HexId.Require(payload.RunId), cancellation);
        if (state.Run.JobId != job.Id || state.Run.Model != binding.Model)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (MayAdopt(job, grant, intent))
        {
            try
            {
                var request = Context(job);
                await EfCoordinationSourceExecutionStore.RequireTerminalReceiptAsync(context, request,
                    grant.Binding().Models, intent.ResultSha256 ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
                    job.UpdatedUtc, cancellation);
                return true;
            }
            catch (DomainException)
            {
                // Never adopt an incomplete, stale or ambiguous source result as a predecessor.
                // Retain the result and close the grant below.
            }
        }

        if (state.Run.Status == EngineeringRunStatus.Running)
        {
            if (job.State is JobState.Cancelled or JobState.Interrupted)
            {
                state.Interrupt(job.State == JobState.Interrupted, job.UpdatedUtc);
            }
            else
            {
                state.Finish(false, job.ErrorCode ?? ErrorCode.DelegationNotAuthorized.Code, job.UpdatedUtc);
            }

            context.AddRange(state.Added);
            ActivityLog.Append(context, state.Activity);
        }

        return false;
    }

    private static async Task<bool> SettleReviewAsync(AppDbContext context, Job job, CoordinationGrant grant,
        CoordinationIntent intent, CoordinationIntentBinding binding, CancellationToken cancellation)
    {
        var role = SourceReviewRoles.FromJobKind(job.Kind);
        var operation = role == Domain.Agents.AgentRole.QaEngineer ? CoordinationOperation.QaReview : CoordinationOperation.LeadReview;
        var review = await EfLeadReviewStore.FindAsync(context, grant.ProjectId, job.Id, role, cancellation);
        var reviewBinding = DelegatedReviewEvidence.ReadReviewBinding(job, role);
        var origin = reviewBinding.CoordinationOrigin;
        if (grant.Phase != CoordinationPhase.SourceAndReview || intent.Operation != operation ||
            origin is null || origin.GrantId != grant.Id || origin.GrantSha256 != grant.BindingSha256 ||
            origin.GrantRevision != grant.Revision || binding.InputSha256 != job.BindingSha256 ||
            binding.PredecessorSha256 != origin.PredecessorSha256 || !review.Matches(reviewBinding, role))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (MayAdopt(job, grant, intent))
        {
            try
            {
                var request = Context(job);
                await EfLeadReviewStore.RequireLeadTerminalReceiptAsync(context, request, grant.Binding().Models,
                    intent.ResultSha256 ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
                    job.UpdatedUtc, cancellation);
                return true;
            }
            catch (DomainException)
            {
                // Keep the review, but do not adopt uncertain evidence as a predecessor.
            }
        }

        if (review.State == LeadReviewState.Running)
        {
            var stopped = job.State == JobState.Cancelled ? LeadReviewState.Cancelled :
                job.State == JobState.Interrupted ? LeadReviewState.Interrupted : LeadReviewState.Failed;
            review.Stop(stopped, ErrorCode.DelegationNotAuthorized, job.UpdatedUtc);
        }

        return false;
    }

    private static async Task<bool> SettleRepairProposalAsync(AppDbContext context, Job job, CoordinationGrant grant,
        CoordinationIntent intent, CoordinationIntentBinding binding, CancellationToken cancellation)
    {
        var request = Context(job);
        var input = request.Payload<CoordinationRepairJob>();
        if (grant.Phase != CoordinationPhase.SourceAndReview || input.GrantId != grant.Id ||
            input.GrantRevision != grant.Revision || input.GrantSha256 != grant.BindingSha256 ||
            input.Operation != intent.Operation || input.Operation is not
                (CoordinationOperation.PrepareLeadRepairProposal or CoordinationOperation.PrepareQaRepairProposal) ||
            input.Digest() != binding.InputSha256 || input.Digest() != job.BindingSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (MayAdopt(job, grant, intent))
        {
            try
            {
                await EfRepairProposalStore.RequireTerminalReceiptAsync(context, request, grant.Binding().Models,
                    intent.ResultSha256 ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
                    job.UpdatedUtc, cancellation);
                return true;
            }
            catch (DomainException)
            {
                // Retain an already saved proposal, but close uncertain authority.
            }
        }

        return false;
    }

    private static async Task<bool> SettlePlanningAsync(AppDbContext context, Job job, CoordinationGrant grant,
        CoordinationIntent intent, CancellationToken cancellation)
    {
        if (grant.Phase != CoordinationPhase.Planning)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (!MayAdopt(job, grant, intent))
        {
            return false;
        }

        // The handler already verifies the mandatory receipt; verify again in the
        // outcome transaction before leaving authority available for a successor.
        try
        {
            await EfCoordinationPlanningFence.RequireReceiptAsync(context, grant, intent, cancellation);
            return true;
        }
        catch (DomainException)
        {
            // A missing or stale receipt must fence authority, not roll back the stop.
        }

        return false;
    }
}
