using CodingAssistant.Application.Coordination;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Jobs;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Close the grant in the same durable transaction as an unsuccessful coordinated job.
/// A committed artifact is retained even if the later runner outcome becomes uncertain.</summary>
internal static class EfCoordinationJobOutcome
{
    public static async Task ApplyAsync(AppDbContext context, Job job, CancellationToken cancellation)
    {
        if (job.Kind != CoordinationPlanningJob.JobKind ||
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
        _ = intent.Binding(grant);
        if (job.ProjectId != grant.ProjectId)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (grant.State != CoordinationGrantState.Approved)
        {
            return;
        }

        if (job.State == JobState.Succeeded && intent.State == CoordinationIntentState.Succeeded)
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
