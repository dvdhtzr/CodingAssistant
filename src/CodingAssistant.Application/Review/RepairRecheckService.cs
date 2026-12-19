using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Review;

/// <summary>Admits, reads and schedules durable repair rechecks. Nothing here writes a finding's state.</summary>
public sealed class RepairRecheckService(IRepairRecheckStore store, JobRunner jobs, IActivityNotifier notifier, TimeProvider clock)
{
    public async Task<RepairRecheckJobView> AdmitAsync(ProjectId project, string cycleId, RepairRecheckRequest request,
        CancellationToken cancellation)
    {
        if (!request.OwnerAuthorized)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return await AdmitCoreAsync(project, JobId.Parse(cycleId), cancellation);
    }

    internal async Task AdmitAfterLineageRepairAsync(ProjectId project, JobId cycle, CancellationToken cancellation) =>
        _ = await AdmitCoreAsync(project, cycle, cancellation);

    private async Task<RepairRecheckJobView> AdmitCoreAsync(ProjectId project, JobId cycle, CancellationToken cancellation)
    {
        var admission = await store.AdmitAsync(project, cycle, clock.GetUtcNow(), cancellation);
        if (admission.Created)
        {
            await jobs.SchedulePersistedAsync(admission.Id, CancellationToken.None);
            await notifier.NotifyAsync(project, CancellationToken.None);
        }

        return await store.GetAsync(project, admission.Id, cancellation);
    }

    public Task<RepairRecheckJobView?> LatestAsync(ProjectId project, string cycleId, CancellationToken cancellation) =>
        store.LatestAsync(project, JobId.Parse(cycleId), cancellation);

    public Task<RepairRecheckJobView> GetAsync(ProjectId project, string recheckId, CancellationToken cancellation) =>
        store.GetAsync(project, JobId.Parse(recheckId), cancellation);
}
