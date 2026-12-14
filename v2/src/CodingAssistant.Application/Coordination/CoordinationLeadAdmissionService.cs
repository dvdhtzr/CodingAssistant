using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Coordination;

public sealed record CoordinatedLeadReservation(JobId JobId, string BindingSha256, bool Created);

public interface ICoordinationLeadAdmissionStore
{
    Task<CoordinatedLeadReservation> ReserveCoordinatedLeadAsync(ProjectId projectId, string grantId,
        int revision, string grantSha256, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now,
        CancellationToken cancellation);

    Task<LeadReviewBinding> RequireCoordinatedLeadAsync(JobContext supplied, bool queued,
        IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation);

    Task RequireRoundAsync(CoordinationLeadRound round, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation);
}

/// <summary>Host-owned model selection and exact independent Lead admission.
/// This service never schedules the reserved review or dispatches inference.</summary>
public sealed class CoordinationLeadAdmissionService(ICoordinationLeadAdmissionStore store,
    CoordinationSourceAuthorityService sourceAuthority, TimeProvider clock)
{
    public async Task<CoordinatedLeadReservation> ReserveAsync(ProjectId project, string grantId,
        int revision, string grantSha256, CancellationToken cancellation) =>
        await store.ReserveCoordinatedLeadAsync(project, grantId, revision, grantSha256,
            await sourceAuthority.ResolvePinsAsync(project, cancellation), clock.GetUtcNow(), cancellation);

    public async Task RequireRoundAsync(CoordinationLeadRound round, CancellationToken cancellation)
    {
        var project = round.Job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        await store.RequireRoundAsync(round, await sourceAuthority.ResolvePinsAsync(project, cancellation),
            clock.GetUtcNow(), cancellation);
    }

    public async Task<LeadReviewBinding> RequireAsync(JobContext job, bool queued, CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        return await store.RequireCoordinatedLeadAsync(job, queued,
            await sourceAuthority.ResolvePinsAsync(project, cancellation), clock.GetUtcNow(), cancellation);
    }
}
