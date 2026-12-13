using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.Coordination;

/// <summary>Only invoked after an actual committed owner decision or durable job success.
/// This is not a polling loop, a retry mechanism or an owner approval.</summary>
public interface ICoordinationPlanningWake
{
    Task AfterCommitAsync(ProjectId project);
}

public sealed partial class CoordinationPlanningService(
    ICoordinationPlanningLifecycleStore store, RoleModelService roleModels, IModelCatalog catalog,
    Lazy<JobRunner> runner, TimeProvider clock, ILogger<CoordinationPlanningService> logger) : ICoordinationPlanningWake
{
    public async Task<CoordinationPlanningGrantView> PreviewAsync(ProjectId project, int durationMinutes,
        CancellationToken cancellation)
    {
        if (durationMinutes is < 1 or > 1440)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var models = await PinsAsync(project, cancellation);
        return await store.PreviewAsync(project, models, clock.GetUtcNow().AddMinutes(durationMinutes), cancellation);
    }

    public async Task<CoordinationPlanningGrantView> ApproveAsync(ProjectId project, CoordinationGrantDecision decision,
        CancellationToken cancellation)
    {
        var models = await PinsAsync(project, cancellation);
        _ = await store.ApproveAsync(project, decision, models, cancellation);
        await AfterCommitAsync(project);
        return await store.ReadAsync(project, CancellationToken.None)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
    }

    public Task<CoordinationPlanningGrantView?> ReadAsync(ProjectId project, CancellationToken cancellation) =>
        store.ReadAsync(project, cancellation);

    public async Task RevokeAsync(ProjectId project, CoordinationGrantDecision decision, CancellationToken cancellation)
    {
        var jobs = await store.RevokeAsync(project, decision, cancellation);
        await CancelAsync(jobs);
    }

    public async Task AfterCommitAsync(ProjectId project)
    {
        CoordinationPlanningGrantView? grant = null;
        try
        {
            grant = await store.ReadAsync(project, CancellationToken.None);
            if (grant is not { State: CoordinationGrantState.Approved })
            {
                return;
            }

            if (clock.GetUtcNow() >= grant.Binding.ExpiresUtc)
            {
                await StopAsync(project, grant, CoordinationStopReason.Expired);
                return;
            }

            var currentPins = await PinsAsync(project, CancellationToken.None);
            if (!grant.Binding.Models.SequenceEqual(currentPins))
            {
                await StopAsync(project, grant, CoordinationStopReason.ModelChanged);
                return;
            }

            var next = await store.AdvanceAsync(project, CancellationToken.None);
            if (next is { Created: true, JobId: { } job })
            {
                // Only the transaction that created the job may notify the queue.
                // A retained reservation is not retried on another wake or restart.
                await runner.Value.SchedulePersistedAsync(job, CancellationToken.None);
            }
        }
        catch (Exception error)
        {
            // The preceding owner approval or artifact commit remains authoritative.
            // Never report it as rolled back or retry a potentially committed successor.
            LogWakeFailed(error, project.Value);
            if (grant is { State: CoordinationGrantState.Approved })
            {
                try
                {
                    await StopAsync(project, grant, CoordinationStopReason.UncertainOutcome);
                }
                catch (Exception stopError)
                {
                    LogWakeFailed(stopError, project.Value);
                }
            }
        }
    }

    private async Task<CoordinationModel[]> PinsAsync(ProjectId project, CancellationToken cancellation)
    {
        var pins = new List<CoordinationModel>();
        foreach (var role in CoordinationOperations.ModelRoles(CoordinationPhase.Planning))
        {
            var model = await roleModels.InstalledAsync(project, role, cancellation);
            var digest = await catalog.DigestAsync(model, cancellation);
            if (!Sha256Hex.IsValid(digest))
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            pins.Add(new(role, model, digest!));
        }

        return [.. pins];
    }

    private async Task StopAsync(ProjectId project, CoordinationPlanningGrantView grant, CoordinationStopReason reason)
    {
        var jobs = await store.InterruptAsync(project, grant.Binding.GrantId, grant.Binding.Revision,
            grant.BindingSha256, reason, CancellationToken.None);
        await CancelAsync(jobs);
    }

    private async Task CancelAsync(IReadOnlyList<JobId> jobs)
    {
        foreach (var job in jobs)
        {
            try
            {
                await runner.Value.CancelAsync(job, CancellationToken.None);
            }
            catch (Exception error)
            {
                // The durable grant is already fenced, even if the cancellation signal fails.
                LogCancellationFailed(error, job.Value);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Coordination continuation stopped or uncertain for project {ProjectId}")]
    private partial void LogWakeFailed(Exception exception, string projectId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Coordination cancellation signal failed for job {JobId}")]
    private partial void LogCancellationFailed(Exception exception, string jobId);
}
