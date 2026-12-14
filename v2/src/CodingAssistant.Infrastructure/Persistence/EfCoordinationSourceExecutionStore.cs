using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EfCoordinationSourceExecutionStore(
    IDbContextFactory<AppDbContext> contexts, TimeProvider clock) : ICoordinationSourceExecutionStore
{
    public async Task<CoordinationSourceAuthority> RequireAsync(JobContext job, bool queued,
        IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var work = await EfEngineeringStore.RequireCoordinatedSourceAsync(context, job, queued,
            currentModels, clock.GetUtcNow(), cancellation);
        var intent = work.Intent.Binding(work.Grant);
        return new(work.Grant.Id, work.Grant.BindingSha256, work.Intent.Id, job.Id.Value, work.State.Run.Id,
            intent.SourceAdmissionSha256 ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
            intent.Model ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
            intent.ModelDigest ?? throw new DomainException(ErrorCode.DelegationNotAuthorized));
    }
}
