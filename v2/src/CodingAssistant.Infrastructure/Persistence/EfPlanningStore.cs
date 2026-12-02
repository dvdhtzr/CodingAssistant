using CodingAssistant.Application.Planning;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Owner of <c>architecture_decisions</c> and <c>implementation_plans</c>. The latest specification
/// comes from the Discovery module's own query (<see cref="EfInterviewStore.LoadAsync(AppDbContext, ProjectId, CancellationToken)"/>)
/// on the same context and transaction, so checks and writes see one consistent state.
/// </summary>
internal sealed class EfPlanningStore(IDbContextFactory<AppDbContext> contexts) : IPlanningStore
{
    public async Task<PlanningState> LoadAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        return await LoadAsync(context, projectId, cancellation);
    }

    public async Task<T> UpdateAsync<T>(ProjectId projectId, ErrorCode conflict,
        Func<PlanningState, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var state = await LoadAsync(context, projectId, cancellation);
        var (result, activity) = change(state);
        context.AddRange(state.Added);
        context.ActivityEvents.AddRange(activity);
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(conflict); // Reviewed, approved or superseded concurrently.
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new DomainException(conflict); // Another proposal took the same revision.
        }

        await transaction.CommitAsync(cancellation);
        return result;
    }

    /// <summary>The planning module's own query, reused by modules that check the plan in their transaction.</summary>
    internal static async Task<PlanningState> LoadAsync(AppDbContext context, ProjectId projectId, CancellationToken cancellation)
    {
        var interview = await EfInterviewStore.LoadAsync(context, projectId, cancellation);
        var decisions = await context.ArchitectureDecisions.Where(d => d.ProjectId == projectId).ToListAsync(cancellation);
        var plans = await context.ImplementationPlans.Where(p => p.ProjectId == projectId).ToListAsync(cancellation);
        return new PlanningState(projectId, interview.LatestSpecification, decisions, plans);
    }
}
