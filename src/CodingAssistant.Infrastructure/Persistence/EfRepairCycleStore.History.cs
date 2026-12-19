using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfRepairCycleStore
{
    public Task<IReadOnlyList<RepairCycleView>> ListAsync(ProjectId project, CancellationToken cancellation) =>
        TransactionAsync<IReadOnlyList<RepairCycleView>>(async context =>
        {
            _ = await EfProjectStore.FindAsync(context, project, cancellation)
                ?? throw new DomainException(ErrorCode.NotFound);
            var rows = await context.Jobs.AsNoTracking().Where(j => j.ProjectId == project &&
                j.Kind == RepairCycleHandler.JobKind).OrderByDescending(j => j.CreatedUtc)
                .ThenByDescending(j => j.Id).Take(201).ToListAsync(cancellation);
            if (rows.Count > 200)
            {
                throw new DomainException(ErrorCode.ProjectSizeLimit);
            }

            var result = new List<RepairCycleView>();
            foreach (var job in rows)
            {
                result.Add(await ViewAsync(context, project, job, cancellation));
            }

            return result;
        }, cancellation);
}
