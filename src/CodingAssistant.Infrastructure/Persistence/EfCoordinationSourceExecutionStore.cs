using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfCoordinationSourceExecutionStore(
    IDbContextFactory<AppDbContext> contexts, TimeProvider clock) : ICoordinationSourceExecutionStore
{
    private IDbContextFactory<AppDbContext> Contexts => contexts;

    private TimeProvider Clock => clock;

    public async Task<CoordinationSourceAuthority> RequireAsync(JobContext job, bool queued,
        IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var work = await EfEngineeringStore.RequireCoordinatedSourceAsync(context, job, queued,
            currentModels, clock.GetUtcNow(), cancellation);
        return ReadAuthority(job, work.State, work.Grant, work.Intent);
    }

    public async Task RequireRoundAsync(CoordinationSourceRound round, IReadOnlyList<CoordinationModel> currentModels,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var work = await EfEngineeringStore.RequireCoordinatedSourceAsync(context, round.Job, false,
            currentModels, clock.GetUtcNow(), cancellation);
        RequireRoundBinding(round, work.State, work.Grant, work.Intent);
    }

    private static void RequireRoundBinding(CoordinationSourceRound round, EngineeringRunState state,
        CoordinationGrant grant, CoordinationIntent intent)
    {
        if (round.Authority != ReadAuthority(round.Job, state, grant, intent) ||
            state.SourceFingerprint() != round.SourceSha256 ||
            state.NextTask is not { Status: EngineeringTaskStatus.Running } task || task.WorkItemId != round.WorkItemId)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    private static CoordinationSourceAuthority ReadAuthority(JobContext job, EngineeringRunState state,
        CoordinationGrant grant, CoordinationIntent reservation)
    {
        var intent = reservation.Binding(grant);
        return new(grant.Id, grant.BindingSha256, reservation.Id, job.Id.Value, state.Run.Id,
            intent.SourceAdmissionSha256 ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
            intent.Model ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
            intent.ModelDigest ?? throw new DomainException(ErrorCode.DelegationNotAuthorized));
    }
}
