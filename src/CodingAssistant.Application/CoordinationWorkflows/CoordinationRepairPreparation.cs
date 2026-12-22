using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.CoordinationWorkflows;

/// <summary>Exact two-review predecessor and immutable ordinary proposal snapshot, with no model or write authority.</summary>
public sealed record CoordinationRepairJob(string GrantId, int GrantRevision, string GrantSha256,
    CoordinationOperation Operation, string SourceResultSha256, string LeadJobId, string LeadResultSha256,
    string QaJobId, string QaResultSha256, string ReviewBindingSha256, string ProposalSha256)
{
    public const string JobKind = "coordination.repair-proposal";

    public string Digest() => CanonicalJson.Hash(this).Value;
}

public sealed record CoordinationRepairReservation(string Disposition, JobId? JobId = null, bool Created = false);

public interface ICoordinationRepairPreparationStore
{
    Task<CoordinationRepairReservation> ReserveNextAsync(ProjectId project, string grantId, int revision,
        string grantSha256, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation);

    Task RequireAsync(JobContext job, bool queued, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now,
        CancellationToken cancellation);

    Task<string> CommitAsync(JobContext job, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now,
        CancellationToken cancellation);

    Task RequireCommittedAsync(JobContext job, string resultSha256, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation);
}

/// <summary>Internal preparation adapter only. No caller schedules a job here.</summary>
public sealed class CoordinationRepairPreparationService(ICoordinationRepairPreparationStore store,
    CoordinationSourceAuthorityService authority, TimeProvider clock)
{
    private Task<CoordinationModel[]> PinsAsync(JobContext job, CancellationToken cancellation) =>
        authority.ResolvePinsAsync(job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized), cancellation);

    public async Task<CoordinationRepairReservation> ReserveNextAsync(ProjectId project, string grantId, int revision,
        string grantSha256, CancellationToken cancellation) => await store.ReserveNextAsync(project, grantId, revision,
            grantSha256, await authority.ResolvePinsAsync(project, cancellation), clock.GetUtcNow(), cancellation);

    public async Task RequireAsync(JobContext job, bool queued, CancellationToken cancellation) =>
        await store.RequireAsync(job, queued, await PinsAsync(job, cancellation), clock.GetUtcNow(), cancellation);

    public async Task<string> CommitAsync(JobContext job, CancellationToken cancellation) =>
        await store.CommitAsync(job, await PinsAsync(job, cancellation), clock.GetUtcNow(), cancellation);

    public async Task RequireCommittedAsync(JobContext job, string resultSha256, CancellationToken cancellation) =>
        await store.RequireCommittedAsync(job, resultSha256, await PinsAsync(job, cancellation), clock.GetUtcNow(), cancellation);
}

internal sealed class CoordinationRepairPreparationHandler(CoordinationRepairPreparationService service,
    IActivityNotifier notifier, ICoordinationSourceWake sourceWake) : IJobHandler
{
    public string Kind => CoordinationRepairJob.JobKind;

    public async Task<ErrorCode?> AdmitAsync(JobContext job, CancellationToken cancellation)
    {
        await service.RequireAsync(job, true, cancellation);
        return null;
    }

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var result = await service.CommitAsync(job, cancellation);
        await service.RequireCommittedAsync(job, result, cancellation);
        await notifier.NotifyAsync(project, CancellationToken.None);
        return JobOutcome.Success;
    }

    public bool MayResume(JobContext job) => false; // One approved attempt.

    public bool HasNextStep(JobContext job) => true;

    public Task AfterSucceededAsync(JobContext job, CancellationToken cancellation) => sourceWake.AfterSucceededAsync(job);
}
