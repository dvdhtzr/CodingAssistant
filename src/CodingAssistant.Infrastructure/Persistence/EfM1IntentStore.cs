using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of M1 control plans, intents and their event stream. Never dispatches.</summary>
internal sealed class EfM1IntentStore(IDbContextFactory<AppDbContext> contexts) : IM1IntentStore
{
    public Task<M1ControlPlanView> DraftAsync(ProjectId projectId, M1DraftPlanRequest request, DateTimeOffset now,
        CancellationToken cancellation) => TransactionAsync(async context =>
    {
        await RequireProjectAsync(context, projectId, cancellation);
        var plan = M1ControlPlan.Draft(projectId, request.ExpectedVersion, await LatestAsync(context, projectId, cancellation),
            request.Summary, now);
        context.M1ControlPlans.Add(plan);
        await context.SaveChangesAsync(cancellation);
        return M1ControlPlanView.From(plan);
    }, cancellation);

    public Task<M1ControlPlanView> ApproveAsync(ProjectId projectId, M1ApprovePlanRequest request, DateTimeOffset now,
        CancellationToken cancellation) => TransactionAsync(async context =>
    {
        await RequireProjectAsync(context, projectId, cancellation);
        var plan = await LatestAsync(context, projectId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (plan.Approve(request.Version, request.Approval, now))
        {
            await context.SaveChangesAsync(cancellation);
        }

        return M1ControlPlanView.From(plan);
    }, cancellation);

    public async Task<M1RunView> CreateAsync(ProjectId projectId, M1CreateIntentRequest request, DateTimeOffset now,
        CancellationToken cancellation)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await TransactionAsync(async context =>
                {
                    if (!HexId.IsValid(request.RequestId))
                    {
                        throw new DomainException(ErrorCode.InvalidRequestId);
                    }

                    if (!Sha256Hex.IsValid(request.PlanHash))
                    {
                        throw new DomainException(ErrorCode.InvalidPlanHash);
                    }

                    if (request.PlanVersion < 1)
                    {
                        throw new DomainException(ErrorCode.InvalidVersion);
                    }

                    await RequireProjectAsync(context, projectId, cancellation);
                    var existing = await context.M1RunIntents.SingleOrDefaultAsync(r => r.RequestId == request.RequestId, cancellation);
                    if (existing is not null)
                    {
                        if (!existing.Matches(projectId, request.PlanVersion, request.PlanHash, request.RequestId))
                        {
                            throw new DomainException(ErrorCode.IdempotencyConflict);
                        }

                        return await ViewAsync(context, existing, cancellation);
                    }

                    var run = M1RunIntent.Create(projectId, request.PlanVersion, request.PlanHash, request.RequestId,
                        await LatestAsync(context, projectId, cancellation), now);
                    context.M1RunIntents.Add(run);
                    context.M1RunEvents.Add(M1RunEvent.Create(run, 1, "IntentCreated", now));
                    await context.SaveChangesAsync(cancellation);
                    return await ViewAsync(context, run, cancellation);
                }, cancellation);
            }
            catch (DbUpdateException exception) when (IsRequestIdUniqueViolation(exception))
            {
                // Another request may have committed the same idempotency key between
                // our read and insert. Re-read from a fresh context and return the
                // durable winner; never expose a raw provider race to the caller.
                await using var context = await contexts.CreateDbContextAsync(cancellation);
                var existing = await context.M1RunIntents.SingleOrDefaultAsync(
                    r => r.RequestId == request.RequestId, cancellation);
                if (existing is not null)
                {
                    if (!existing.Matches(projectId, request.PlanVersion, request.PlanHash, request.RequestId))
                    {
                        throw new DomainException(ErrorCode.IdempotencyConflict);
                    }

                    return await ViewAsync(context, existing, cancellation);
                }

                if (attempt >= 2)
                {
                    throw;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(20 * (attempt + 1)), cancellation);
            }
        }
    }

    public Task<IReadOnlyList<M1RunView>> ListAsync(ProjectId projectId, int limit, CancellationToken cancellation) =>
        TransactionAsync<IReadOnlyList<M1RunView>>(async context =>
        {
            await RequireProjectAsync(context, projectId, cancellation);
            var runs = await context.M1RunIntents.Where(r => r.ProjectId == projectId)
                .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Take(limit).ToListAsync(cancellation);
            var result = new List<M1RunView>(runs.Count);
            foreach (var run in runs)
            {
                result.Add(await ViewAsync(context, run, cancellation));
            }

            return result;
        }, cancellation);

    public Task<M1RunView> GetAsync(string id, CancellationToken cancellation) =>
        TransactionAsync(async context => await ViewAsync(context, await FindAsync(context, id, cancellation), cancellation), cancellation);

    public Task<M1ExecutionView> GetExecutionAsync(string id, CancellationToken cancellation) =>
        TransactionAsync(async context => await ExecutionAsync(context, await FindAsync(context, id, cancellation), cancellation), cancellation);

    public Task<M1ExecutionView> PrepareAsync(string id, M1HostPreview preview, DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var run = await FindAsync(context, id, cancellation);
            if (run.Prepare(await LatestAsync(context, run.ProjectId, cancellation), preview.Plan, preview.Hash, now))
            {
                await AppendAsync(context, run, "ExecutionPlanPrepared", now, cancellation);
            }

            return await ExecutionAsync(context, run, cancellation);
        }, cancellation);

    public Task<M1ExecutionView> AuthorizeAsync(string id, string? approval, DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var run = await FindAsync(context, id, cancellation);
            // Revalidate the persisted preview before accepting any approval.
            _ = await ExecutionAsync(context, run, cancellation);
            if (run.Authorize(await LatestAsync(context, run.ProjectId, cancellation), approval, now))
            {
                await AppendAsync(context, run, "ExecutionAuthorized", now, cancellation);
            }

            return await ExecutionAsync(context, run, cancellation);
        }, cancellation);

    public Task<M1RunView> CancelAsync(string id, bool executionOnly, DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var run = await FindAsync(context, id, cancellation);
            if (executionOnly && run.ExecutionHash is null)
            {
                throw new DomainException(ErrorCode.NotFound);
            }

            if (!executionOnly && run.State != M1RunState.Cancelled && run.ExecutionHash is not null)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            if (run.Cancel(now))
            {
                await AppendAsync(context, run, executionOnly ? "ExecutionCancelled" : "IntentCancelled", now, cancellation);
            }

            return await ViewAsync(context, run, cancellation);
        }, cancellation);

    public Task<M1RunEventPage> ReadEventsAsync(string id, long after, int limit, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            _ = await FindAsync(context, id, cancellation);
            var rows = await context.M1RunEvents.Where(e => e.RunId == id && e.Sequence > after)
                .OrderBy(e => e.Sequence).Take(limit).ToListAsync(cancellation);
            var events = rows.Select(M1RunReceipt.From).ToArray();
            return new M1RunEventPage(events, events.Length == 0 ? after : events[^1].Sequence);
        }, cancellation);

    public async Task StartClosedAsync(string id, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var run = await FindAsync(context, id, cancellation);
        // No live runtime exists. Never reuse the saved preview as a fresh observation.
        run.Start(await LatestAsync(context, run.ProjectId, cancellation), null, null);
        throw new DomainException(ErrorCode.ExecutionUnavailable);
    }

    public Task<M1ResultView> GetResultAsync(string id, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var run = await FindAsync(context, id, cancellation);
            var plan = await ExecutionAsync(context, run, cancellation);
            // No qualified M1 result reader exists in v2. Even a terminal state is not evidence.
            return new M1ResultView(run.Id, plan.PlanHash, run.State.ToString(), false, null, false,
                run.State is M1RunState.Starting or M1RunState.Running or M1RunState.Cancelling or M1RunState.RecoveryBlocked);
        }, cancellation);

    public async Task RecoverClosedAsync(string id, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var run = await FindAsync(context, id, cancellation);
        if (run.State != M1RunState.RecoveryBlocked)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        // Linux M1 reconciliation is not the Windows pilot cleanup protocol.
        // Refuse until the exact M1 runtime can independently prove cleanup.
        throw new DomainException(ErrorCode.ExecutionUnavailable);
    }

    public async Task RecoverInterruptedAsync(DateTimeOffset now, CancellationToken cancellation)
    {
        await TransactionAsync(async context =>
        {
            var rows = await context.M1RunIntents.Where(r => r.State == M1RunState.Starting ||
                r.State == M1RunState.Running || r.State == M1RunState.Cancelling).ToListAsync(cancellation);
            foreach (var run in rows)
            {
                if (run.MarkRecoveryBlocked(now))
                {
                    await AppendAsync(context, run, "ExecutionRecoveryBlocked", now, cancellation);
                }
            }

            return true;
        }, cancellation);
    }

    private async Task<T> TransactionAsync<T>(Func<AppDbContext, Task<T>> action, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var result = await action(context);
        await transaction.CommitAsync(cancellation);
        return result;
    }

    private static async Task RequireProjectAsync(AppDbContext context, ProjectId id, CancellationToken cancellation)
    {
        _ = await EfProjectStore.FindAsync(context, id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
    }

    private static Task<M1ControlPlan?> LatestAsync(AppDbContext context, ProjectId id, CancellationToken cancellation) =>
        context.M1ControlPlans.Where(p => p.ProjectId == id).OrderByDescending(p => p.Version).FirstOrDefaultAsync(cancellation);

    private static async Task<M1RunIntent> FindAsync(AppDbContext context, string id, CancellationToken cancellation) =>
        await context.M1RunIntents.SingleOrDefaultAsync(r => r.Id == id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);

    private static async Task<long> LastSequenceAsync(AppDbContext context, string id, CancellationToken cancellation) =>
        await context.M1RunEvents.Where(e => e.RunId == id).MaxAsync(e => (long?)e.Sequence, cancellation) ?? 0;

    private static bool IsRequestIdUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException sqlite &&
        sqlite.SqliteErrorCode == 19 &&
        sqlite.Message.Contains("m1_run_intents", StringComparison.OrdinalIgnoreCase) &&
        sqlite.Message.Contains("request_id", StringComparison.OrdinalIgnoreCase);

    private static async Task AppendAsync(AppDbContext context, M1RunIntent run, string kind, DateTimeOffset now,
        CancellationToken cancellation)
    {
        var previous = await LastSequenceAsync(context, run.Id, cancellation);
        context.M1RunEvents.Add(M1RunEvent.Create(run, checked(previous + 1), kind, now));
        await context.SaveChangesAsync(cancellation);
    }

    private static async Task<M1RunView> ViewAsync(AppDbContext context, M1RunIntent run, CancellationToken cancellation)
    {
        var latest = await LatestAsync(context, run.ProjectId, cancellation);
        var current = latest is { Status: M1ControlPlanStatus.Approved } && latest.Version == run.PlanVersion &&
            latest.PlanHash == run.PlanHash;
        return new M1RunView(run.Id, run.ProjectId.Value, run.PlanVersion, run.PlanHash, run.State.ToString(),
            current, false, run.CreatedUtc, run.UpdatedUtc, await LastSequenceAsync(context, run.Id, cancellation));
    }

    private static async Task<M1ExecutionView> ExecutionAsync(AppDbContext context, M1RunIntent run, CancellationToken cancellation)
    {
        var created = await context.M1RunEvents.Where(e => e.RunId == run.Id && e.Kind == "ExecutionPlanPrepared")
            .Select(e => (DateTimeOffset?)e.CreatedUtc).SingleOrDefaultAsync(cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        return M1ExecutionView.From(run, created);
    }
}
