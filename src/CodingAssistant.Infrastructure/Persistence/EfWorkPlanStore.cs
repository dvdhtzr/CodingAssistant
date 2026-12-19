using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Delegation;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Planning;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Owner of <c>work_plan_revisions</c>. Every row belongs to one approved plan. Revision 0 is not stored: it is the
/// approved plan's initial graph, derived on read. Each reorganization appends one row, and a duplicate revision is
/// refused as STALE_REVISION. Rows of a superseded plan stay stored but are never read as the current graph.
/// </summary>
internal sealed class EfWorkPlanStore(IDbContextFactory<AppDbContext> contexts, IPlanningStore planning,
    IDelegationStore delegations, IEngineeringStore engineering, TimeProvider clock) : IWorkPlanStore
{
    private const int SqliteConstraintPrimaryKey = 1555;
    private const int SqliteConstraintUnique = 2067;

    public async Task<WorkPlanSnapshot> CurrentAsync(ProjectId project, CancellationToken cancellation)
    {
        await using (var context = await contexts.CreateDbContextAsync(cancellation))
        {
            if (!await context.Projects.AnyAsync(p => p.Id == project, cancellation))
            {
                throw new DomainException(ErrorCode.NotFound);
            }
        }

        var plan = await ApprovedPlanAsync(project, cancellation) ?? throw new DomainException(ErrorCode.InvalidState);
        var graph = await LatestGraphAsync(project, plan, cancellation);
        var run = await engineering.LatestAsync(project, cancellation);
        var source = run?.SourceFingerprint() ?? SourceFingerprints.OfAny([]);
        var state = await delegations.LoadAsync(project, cancellation);
        return new WorkPlanSnapshot(graph, plan.PlanSha256, source, state);
    }

    public Task AppendAsync(ProjectId project, string planSha256, WorkPlanGraph graph, CancellationToken cancellation) =>
        AppendObservedAsync(project, planSha256, graph, null, cancellation);

    public async Task AppendObservedAsync(ProjectId project, string planSha256, WorkPlanGraph graph, ActivityEvent? observation,
        CancellationToken cancellation)
    {
        using var timing = Ao4PerformanceDiagnostics.Start("store.work-plan");
        if (await ApprovedPlanAsync(project, cancellation) is not { } plan || plan.PlanSha256 != planSha256)
        {
            throw new DomainException(ErrorCode.StaleImplementationPlan);
        }

        using var contextTiming = Ao4PerformanceDiagnostics.Start("store.work-plan.context-acquire");
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        contextTiming?.Stop();
        using var transactionTiming = Ao4PerformanceDiagnostics.Start("store.work-plan.transaction-begin");
        await using var transaction = observation is null ? null : await context.Database.BeginTransactionAsync(cancellation);
        transactionTiming?.Stop();
        var packages = JsonSerializer.Serialize(graph.Packages);
        context.WorkPlanRevisions.Add(new WorkPlanRevisionRow(project, planSha256, graph.Revision, packages, clock.GetUtcNow()));
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateException error) when (IsDuplicateRevision(error))
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        if (transaction is not null && observation is not null)
        {
            await EfOptionalArtifactReceipt.TryAppendAsync(context, project, observation, cancellation);
            await transaction.CommitAsync(cancellation);
        }
    }

    private async Task<WorkPlanGraph> LatestGraphAsync(ProjectId project, ImplementationPlan plan, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var latest = await context.WorkPlanRevisions.AsNoTracking()
            .Where(r => r.ProjectId == project && r.PlanSha256 == plan.PlanSha256)
            .OrderByDescending(r => r.Revision)
            .FirstOrDefaultAsync(cancellation);
        if (latest is null)
        {
            return WorkPlanGraph.Initial(plan.Outline);
        }

        var packages = JsonSerializer.Deserialize<WorkPlanPackage[]>(latest.PackagesJson)
            ?? throw new DomainException(ErrorCode.InvalidState);
        return WorkPlanGraph.Restore(latest.Revision, packages);
    }

    /// <summary>The latest plan when it is approved; null while it is only proposed or when there is none.</summary>
    private async Task<ImplementationPlan?> ApprovedPlanAsync(ProjectId project, CancellationToken cancellation) =>
        (await planning.LoadAsync(project, cancellation)).LatestPlan is { Status: ImplementationPlanStatus.Approved } plan
            ? plan
            : null;

    private static bool IsDuplicateRevision(DbUpdateException error) =>
        error.InnerException is Microsoft.Data.Sqlite.SqliteException sqlite &&
        sqlite.SqliteExtendedErrorCode is SqliteConstraintPrimaryKey or SqliteConstraintUnique;
}
