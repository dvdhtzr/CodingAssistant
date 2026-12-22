using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

public sealed record CoordinatedLeadReservation(JobId JobId, string BindingSha256, bool Created);

public sealed record CoordinatedLeadCandidate(LeadReviewResult Result, CoordinationLeadFileEvidence Evidence);

public sealed record CoordinatedQaCandidate(QaReviewResult Result, CoordinationLeadFileEvidence Evidence);

public interface ICoordinationLeadAdmissionStore
{
    Task<CoordinatedLeadReservation> ReserveCoordinatedLeadAsync(ProjectId projectId, string grantId,
        int revision, string grantSha256, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now,
        CancellationToken cancellation, AgentRole role = AgentRole.LeadSoftwareEngineer);

    Task<LeadReviewBinding> RequireCoordinatedLeadAsync(JobContext supplied, bool queued,
        IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation);

    Task RequireRoundAsync(CoordinationLeadRound round, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation);

    Task<CoordinationLeadFileEvidence> RecordValidatedAsync(CoordinationLeadRound round, AcceptedAgentReply receipt,
        IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation);

    Task<LeadReviewWork> RequireWorkAsync(JobContext job, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation);

    Task<string> CompleteAsync(JobContext job, IReadOnlyList<CoordinatedLeadCandidate> candidates,
        IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation);

    Task<string> CompleteQaAsync(JobContext job, IReadOnlyList<CoordinatedQaCandidate> candidates,
        IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation);

    Task RequireCommittedAsync(JobContext job, string resultSha256, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation);
}

/// <summary>Host-owned model selection and exact independent Lead admission.
/// This service never schedules the reserved review or dispatches inference.</summary>
public sealed class CoordinationLeadAdmissionService(ICoordinationLeadAdmissionStore store,
    ICoordinationSourceRounds sourceAuthority, TimeProvider clock) : ICoordinationLeadRounds
{
    public async Task<CoordinatedLeadReservation> ReserveAsync(ProjectId project, string grantId,
        int revision, string grantSha256, CancellationToken cancellation) =>
        await store.ReserveCoordinatedLeadAsync(project, grantId, revision, grantSha256,
            await sourceAuthority.ResolvePinsAsync(project, cancellation), clock.GetUtcNow(), cancellation);

    public async Task<CoordinatedLeadReservation> ReserveQaAsync(ProjectId project, string grantId,
        int revision, string grantSha256, CancellationToken cancellation) =>
        await store.ReserveCoordinatedLeadAsync(project, grantId, revision, grantSha256,
            await sourceAuthority.ResolvePinsAsync(project, cancellation), clock.GetUtcNow(), cancellation, AgentRole.QaEngineer);

    public async Task RequireRoundAsync(CoordinationLeadRound round, CancellationToken cancellation)
    {
        var project = round.Job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        await store.RequireRoundAsync(round, await sourceAuthority.ResolvePinsAsync(project, cancellation),
            clock.GetUtcNow(), cancellation);
    }

    private Task<CoordinationModel[]> ResolvePinsAsync(JobContext job, CancellationToken cancellation) =>
        sourceAuthority.ResolvePinsAsync(job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
            cancellation);

    public async Task<CoordinationLeadFileEvidence> RecordValidatedAsync(CoordinationLeadRound round, AcceptedAgentReply receipt,
        CancellationToken cancellation) =>
        await store.RecordValidatedAsync(round, receipt, await ResolvePinsAsync(round.Job, cancellation),
            clock.GetUtcNow(), cancellation);

    public async Task<LeadReviewWork> RequireWorkAsync(JobContext job, CancellationToken cancellation) =>
        await store.RequireWorkAsync(job, await ResolvePinsAsync(job, cancellation), clock.GetUtcNow(), cancellation);

    public async Task<string> CompleteAsync(JobContext job, IReadOnlyList<CoordinatedLeadCandidate> candidates,
        CancellationToken cancellation) =>
        await store.CompleteAsync(job, candidates, await ResolvePinsAsync(job, cancellation), clock.GetUtcNow(), cancellation);

    public async Task<string> CompleteQaAsync(JobContext job, IReadOnlyList<CoordinatedQaCandidate> candidates,
        CancellationToken cancellation) =>
        await store.CompleteQaAsync(job, candidates, await ResolvePinsAsync(job, cancellation), clock.GetUtcNow(), cancellation);

    public async Task RequireCommittedAsync(JobContext job, string resultSha256, CancellationToken cancellation) =>
        await store.RequireCommittedAsync(job, resultSha256, await ResolvePinsAsync(job, cancellation),
            clock.GetUtcNow(), cancellation);

    public async Task<LeadReviewBinding> RequireAsync(JobContext job, bool queued, CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        return await store.RequireCoordinatedLeadAsync(job, queued,
            await sourceAuthority.ResolvePinsAsync(project, cancellation), clock.GetUtcNow(), cancellation);
    }
}
