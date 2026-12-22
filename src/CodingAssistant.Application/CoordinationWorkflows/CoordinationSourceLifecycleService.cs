using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.CoordinationWorkflows;

/// <summary>Owner-confirmed source-only admission and exact durable after-success wake.
/// No endpoint or feature flag activates this service in EF4.4.</summary>
public sealed partial class CoordinationSourceLifecycleService(ICoordinationSourceLifecycleStore store,
    ICoordinationSourceAdmissionStore admission, CoordinationSourceAuthorityService authority,
    Lazy<JobRunner> runner, IActivityNotifier notifier, TimeProvider clock,
    ILogger<CoordinationSourceLifecycleService> logger) : ICoordinationSourceWake
{
    public async Task<CoordinationPlanningGrantView> PreviewAsync(ProjectId project, int durationMinutes,
        CancellationToken cancellation)
    {
        if (durationMinutes is < 1 or > 1440)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var pins = await authority.ResolvePinsAsync(project, cancellation);
        var preview = await store.PreviewSourceGrantAsync(project, pins, clock.GetUtcNow().AddMinutes(durationMinutes), cancellation);
        await NotifyAsync(project);
        return preview;
    }

    public async Task<CoordinationPlanningGrantView> ApproveAsync(ProjectId project, CoordinationGrantDecision decision,
        CancellationToken cancellation)
    {
        var pins = await authority.ResolvePinsAsync(project, cancellation);
        var approved = await store.ApproveSourceGrantAsync(project, decision, pins, cancellation);
        await NotifyAsync(project);
        return approved; // Approval alone never schedules source or inference.
    }

    public Task<CoordinationPlanningGrantView?> ReadAsync(ProjectId project, CancellationToken cancellation) =>
        store.ReadSourceGrantAsync(project, cancellation);

    public Task<CoordinationReconciliation> ReconcileAsync(ProjectId project, CoordinationPhase phase,
        string grantId, CancellationToken cancellation) => store.ReconcileAsync(project, phase, grantId, cancellation);

    public async Task<CoordinationSourceConfirmation> PreviewSourceAsync(ProjectId project, string grantId, int revision,
        string grantSha256, CancellationToken cancellation) =>
        await admission.PreviewSourceAsync(project, grantId, revision, grantSha256,
            await authority.ResolvePinsAsync(project, cancellation), clock.GetUtcNow(), cancellation);

    public async Task<CoordinationSourceAdmission> ConfirmSourceAsync(ProjectId project, CoordinationSourceDecision decision,
        CancellationToken cancellation)
    {
        var pins = await authority.ResolvePinsAsync(project, cancellation);
        CoordinationSourceAdmission result;
        try
        {
            result = await admission.ConfirmSourceAsync(project, decision, pins, clock.GetUtcNow(), cancellation);
        }
        catch (Exception error) when (error is not DomainException)
        {
            // A lost commit acknowledgement is not permission to try admission again.
            if (error is OperationCanceledException && cancellation.IsCancellationRequested &&
                await NothingReservedAsync(project, decision.GrantId))
            {
                throw; // Aborted before anything committed: the grant stays usable.
            }

            LogWakeFailed(logger, error, project.Value);
            await StopAsync(project, decision.GrantId, decision.Revision, decision.GrantSha256,
                CoordinationStopReason.UncertainOutcome);
            throw;
        }

        if (result.Created)
        {
            try
            {
                // Only the creator of the committed reservation may notify the runner.
                await runner.Value.SchedulePersistedAsync(result.JobId, CancellationToken.None);
            }
            catch (Exception error)
            {
                LogWakeFailed(logger, error, project.Value);
                await StopAsync(project, decision.GrantId, decision.Revision, decision.GrantSha256,
                    CoordinationStopReason.UncertainOutcome);
                throw;
            }
        }

        await NotifyAsync(project);
        return result;
    }

    private async Task<bool> NothingReservedAsync(ProjectId project, string grantId)
    {
        try
        {
            var state = await store.ReconcileAsync(project, CoordinationPhase.SourceAndReview, grantId,
                CancellationToken.None);
            return state.Entries.Count == 0;
        }
        catch (Exception exception)
        {
            LogReservationsUnknown(logger, exception, project.Value);
            return false; // Unknown outcome stays fail-closed.
        }
    }

    public async Task RevokeAsync(ProjectId project, CoordinationGrantDecision decision, CancellationToken cancellation)
    {
        var jobs = await store.RevokeSourceGrantAsync(project, decision, cancellation);
        await CancelAsync(jobs);
        await NotifyAsync(project);
    }

    public async Task AfterSucceededAsync(JobContext job)
    {
        CoordinationSourceWakeIdentity? identity = null;
        var reason = CoordinationStopReason.UncertainOutcome;
        try
        {
            identity = await store.IdentifyWakeAsync(job, CancellationToken.None);
            if (identity is not { State: CoordinationGrantState.Approved })
            {
                return;
            }

            if (clock.GetUtcNow() >= identity.ExpiresUtc)
            {
                await StopAsync(identity.ProjectId, identity.GrantId, identity.Revision, identity.GrantSha256,
                    CoordinationStopReason.Expired);
                return;
            }

            reason = CoordinationStopReason.ModelChanged;
            var pins = await authority.ResolvePinsAsync(identity.ProjectId, CancellationToken.None);
            reason = CoordinationStopReason.UncertainOutcome;
            var next = await store.AdvanceSourceAsync(identity, pins, CancellationToken.None);
            if (next is { Created: true, JobId: { } reserved })
            {
                await runner.Value.SchedulePersistedAsync(reserved, CancellationToken.None);
            }

            await NotifyAsync(identity.ProjectId);
        }
        catch (Exception error)
        {
            if (error is DomainException { Error: var code })
            {
                reason = code == ErrorCode.LocalModelUnavailable ? CoordinationStopReason.ModelChanged :
                    code == ErrorCode.Busy ? CoordinationStopReason.ConflictingOperation : reason;
            }

            LogWakeFailed(logger, error, job.ProjectId?.Value ?? "");
            if (identity is { State: CoordinationGrantState.Approved })
            {
                try
                {
                    await StopAsync(identity.ProjectId, identity.GrantId, identity.Revision, identity.GrantSha256, reason);
                }
                catch (Exception stopError)
                {
                    LogWakeFailed(logger, stopError, identity.ProjectId.Value);
                }
            }
        }
    }

    public async Task ExpireDueAsync(CancellationToken cancellation)
    {
        var expired = await store.ExpireDueAsync(cancellation);
        await CancelAsync(expired.Jobs);
        foreach (var project in expired.Projects)
        {
            await NotifyAsync(project);
        }
    }

    private async Task StopAsync(ProjectId project, string grantId, int revision, string grantSha256,
        CoordinationStopReason reason)
    {
        var jobs = await store.InterruptSourceAsync(project, grantId, revision, grantSha256, reason, CancellationToken.None);
        await CancelAsync(jobs);
        await NotifyAsync(project);
    }

    private async Task CancelAsync(IReadOnlyList<JobId> jobs)
    {
        foreach (var job in jobs.Distinct())
        {
            try
            {
                await runner.Value.CancelAsync(job, CancellationToken.None);
            }
            catch (Exception error)
            {
                LogCancellationFailed(logger, error, job.Value);
            }
        }
    }

    private async Task NotifyAsync(ProjectId project)
    {
        try
        {
            await notifier.NotifyAsync(project, CancellationToken.None);
        }
        catch (Exception error)
        {
            LogWakeFailed(logger, error, project.Value);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Source coordination stopped or uncertain for project {ProjectId}")]
    private static partial void LogWakeFailed(ILogger logger, Exception exception, string projectId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Source reservations of project {ProjectId} could not be read; assuming there are some")]
    private static partial void LogReservationsUnknown(ILogger logger, Exception exception, string projectId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Coordination cancellation signal failed for job {JobId}")]
    private static partial void LogCancellationFailed(ILogger logger, Exception exception, string jobId);
}
