using System.Text.Json;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Jobs;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Close the grant in the same durable transaction as an unsuccessful coordinated job.
/// A committed artifact is retained even if the later runner outcome becomes uncertain.</summary>
internal static class EfCoordinationJobOutcome
{
    public static async Task ApplyAsync(AppDbContext context, Job job, CancellationToken cancellation)
    {
        if ((job.Kind != CoordinationPlanningJob.JobKind && job.Kind != EngineeringService.JobKind) ||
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

        if (job.Kind == EngineeringService.JobKind)
        {
            // Only stop the exact attached coordinated source run. No source receipt
            // reader is enabled yet, so even a claimed success must stop uncertain.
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
                context.ActivityEvents.AddRange(state.Activity);
            }
        }
        else if (grant.Phase != CoordinationPhase.Planning)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (grant.State != CoordinationGrantState.Approved)
        {
            return;
        }

        if (job.Kind == CoordinationPlanningJob.JobKind && job.State == JobState.Succeeded &&
            intent.State == CoordinationIntentState.Succeeded)
        {
            // The handler already verifies the mandatory receipt; verify again in the
            // outcome transaction before leaving authority available for a successor.
            await EfCoordinationPlanningFence.RequireReceiptAsync(context, grant, intent, cancellation);
            return;
        }

        var reason = job.State == JobState.Succeeded || intent.State == CoordinationIntentState.Succeeded
            ? CoordinationStopReason.UncertainOutcome : CoordinationStopReason.FailedPredecessor;
        var history = await context.CoordinationIntents.Where(i => i.ProjectId == grant.ProjectId &&
            i.GrantId == grant.Id).ToListAsync(cancellation);
        EfCoordinationPlanningLifecycleStore.Stop(context, grant, history,
            job.UpdatedUtc >= grant.ExpiresUtc ? CoordinationStopReason.Expired : reason, job.UpdatedUtc);
    }
}
