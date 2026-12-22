using CodingAssistant.Application.Coordination;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfCoordinationPlanningLifecycleStore
{
    internal static async Task StopAndFenceAsync(AppDbContext context, CoordinationGrant grant,
        IReadOnlyList<CoordinationIntent> history, CoordinationStopReason reason, DateTimeOffset now,
        CancellationToken cancellation)
    {
        Stop(context, grant, history, reason, now);
        await FenceLeasesAsync(context, grant, history, now, cancellation);
    }

    // Fence only provider requests attached to this grant's exact durable jobs.
    // Accepted historical leases are immutable. A stopped lease is not evidence
    // that a provider acknowledged cancellation; it can no longer admit a result.
    private static async Task FenceLeasesAsync(AppDbContext context, CoordinationGrant grant,
        IReadOnlyList<CoordinationIntent> history, DateTimeOffset now, CancellationToken cancellation)
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var leases = await context.InferenceLeases.Where(l => l.ProjectId == grant.ProjectId &&
            l.State == InferenceLeaseState.Active).ToListAsync(cancellation);
        foreach (var intent in history)
        {
            var binding = intent.Binding(grant);
            var jobId = JobId.Parse(intent.JobId);
            string? reference = null;
            string? prefix = null;
            switch (intent.Operation)
            {
                case CoordinationOperation.AdmitInitialSource:
                    var runId = await context.EngineeringRuns.Where(r => r.ProjectId == grant.ProjectId &&
                        r.JobId == jobId).Select(r => r.Id).SingleOrDefaultAsync(cancellation);
                    if (runId is not null)
                    {
                        prefix = "engineering:" + runId + ":";
                    }

                    break;
                case CoordinationOperation.LeadReview:
                    prefix = "lead-review:" + intent.JobId + ":";
                    break;
                case CoordinationOperation.QaReview:
                    prefix = "qa-review:" + intent.JobId + ":";
                    break;
                case CoordinationOperation.PrepareLeadRepairProposal:
                case CoordinationOperation.PrepareQaRepairProposal:
                    break; // deterministic preparation has no provider lease
                default:
                    reference = "coordination:" + intent.JobId;
                    break;
            }

            foreach (var lease in leases.Where(l => l.State == InferenceLeaseState.Active && l.Role == binding.Role &&
                l.Model == binding.Model && (reference == l.ReferenceId ||
                    (prefix is not null && l.ReferenceId.StartsWith(prefix, StringComparison.Ordinal)))))
            {
                lease.Finish(InferenceLeaseState.Interrupted, now);
                ActivityLog.Append(context, ActivityEvent.Create(grant.ProjectId, "CoordinationProviderLeaseFenced", now,
                    new ActivityDetails(ActivityActors.From(lease.Role), ReferenceType: "OllamaRequest",
                        ReferenceId: lease.Id, SourceSha256: lease.SourceSha256, Model: lease.Model)));
            }
        }
    }

    internal static void Stop(AppDbContext context, CoordinationGrant grant, IReadOnlyList<CoordinationIntent> history,
        CoordinationStopReason reason, DateTimeOffset now)
    {
        foreach (var intent in history.Where(i => i.State == CoordinationIntentState.Reserved))
        {
            intent.Stop(grant, CoordinationIntentState.Interrupted, reason, now);
        }

        if (reason == CoordinationStopReason.Expired)
        {
            grant.Expire(now);
        }
        else
        {
            grant.Interrupt(reason, now);
        }

        ActivityLog.Append(context, Event(grant, "CoordinationGrantInterrupted", now));
    }
}
