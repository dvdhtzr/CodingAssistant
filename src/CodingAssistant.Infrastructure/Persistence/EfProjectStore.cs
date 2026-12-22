using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of the <c>projects</c> table.</summary>
internal sealed class EfProjectStore(IDbContextFactory<AppDbContext> contexts) : IProjectStore
{
    private const int SqliteConstraint = 19;

    public async Task<Project?> FindAsync(ProjectId id, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await FindAsync(context, id, cancellation);
    }

    internal static Task<Project?> FindAsync(AppDbContext context, ProjectId id, CancellationToken cancellation) =>
        context.Projects.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, cancellation);

    public async Task<Project?> FindByRequestAsync(string requestId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.Projects.AsNoTracking().SingleOrDefaultAsync(p => p.RequestId == requestId, cancellation);
    }

    public async Task<bool> TryAddAsync(Project project, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.Projects.Add(project);
        try
        {
            await context.SaveChangesAsync(cancellation);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: SqliteConstraint })
        {
            return false; // A concurrent create with the same request ID won.
        }
    }

    public async Task<IReadOnlyList<Project>> ListAsync(int limit, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.Projects.AsNoTracking()
            .OrderByDescending(p => p.CreatedUtc).ThenByDescending(p => p.Id)
            .Take(limit)
            .ToListAsync(cancellation);
    }

    public async Task<bool> DeleteAsync(ProjectId id, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        // The check and the delete share one transaction, so no job can start between them.
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        if (await EfJobStore.HasUnfinishedAsync(context, id, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }

        var deleted = await context.Projects.Where(p => p.Id == id).ExecuteDeleteAsync(cancellation) == 1;
        await transaction.CommitAsync(cancellation);
        return deleted;
    }

    public async Task<bool> ResetAsync(ProjectId id, WorkflowResetScope scope, string requestId, DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        if (!await EfWorkflowReset.ApplyAsync(context, id, scope, requestId, now, cancellation))
        {
            return false;
        }

        await transaction.CommitAsync(cancellation);
        return true;
    }
}
