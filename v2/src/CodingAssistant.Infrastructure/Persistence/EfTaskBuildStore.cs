using CodingAssistant.Application.Drafts;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of task_builds and task_build_events. The current contract is checked inside the same transaction.</summary>
internal sealed class EfTaskBuildStore(IDbContextFactory<AppDbContext> contexts) : ITaskBuildStore
{
    public async Task<TaskAgentContractPreview> PreviewAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var preview = await PreviewAsync(context, projectId, cancellation);
        await transaction.CommitAsync(cancellation);
        return preview;
    }

    public async Task<TaskBuildSnapshot?> LatestAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        _ = await RequireProjectAsync(context, projectId, cancellation);
        var build = await context.TaskBuilds.Where(b => b.ProjectId == projectId)
            .OrderByDescending(b => b.CreatedUtc).ThenByDescending(b => b.Id).FirstOrDefaultAsync(cancellation);
        var result = build is null ? null : await SnapshotAsync(context, build, cancellation);
        await transaction.CommitAsync(cancellation);
        return result;
    }

    public async Task<TaskBuildSnapshot> GetAsync(string buildId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var result = await SnapshotAsync(context, await FindAsync(context, buildId, cancellation), cancellation);
        await transaction.CommitAsync(cancellation);
        return result;
    }

    public async Task<TaskBuildSnapshot> PrepareAsync(ProjectId projectId, string requestId, DateTimeOffset now,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var preview = await PreviewAsync(context, projectId, cancellation);
        TaskAgentContract.RequireProfile(preview, projectId);
        var existing = await context.TaskBuilds.SingleOrDefaultAsync(b => b.RequestId == requestId, cancellation);
        if (existing is not null)
        {
            if (!existing.Matches(projectId, preview))
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            var previous = await SnapshotAsync(context, existing, cancellation);
            await transaction.CommitAsync(cancellation);
            return previous;
        }

        var build = TaskBuild.Prepare(projectId, requestId, preview, now);
        context.TaskBuilds.Add(build);
        context.TaskBuildEvents.Add(TaskBuildEvent.Create(build.Id, 1, "TaskScopePrepared", now));
        await context.SaveChangesAsync(cancellation);
        var result = await SnapshotAsync(context, build, cancellation);
        await transaction.CommitAsync(cancellation);
        return result;
    }

    public Task<TaskBuildSnapshot> AcknowledgeAsync(string buildId, string? approval, DateTimeOffset now,
        CancellationToken cancellation) =>
        ChangeAsync(buildId, now, "TaskScopeAcknowledged", async (context, build) =>
        {
            await RequireCurrentAsync(context, build, cancellation);
            return build.Acknowledge(approval, now);
        }, cancellation);

    public Task<TaskBuildSnapshot> CancelAsync(string buildId, DateTimeOffset now, CancellationToken cancellation) =>
        ChangeAsync(buildId, now, "TaskScopeCancelled", (_, build) => Task.FromResult(build.Cancel(now)), cancellation);

    public async Task RequireStartGateAsync(string buildId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var build = await FindAsync(context, buildId, cancellation);
        build.RequireAcknowledged();
        await RequireCurrentAsync(context, build, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public async Task<TaskBuildEventPage> ReadEventsAsync(string buildId, int after, int limit, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        _ = await FindAsync(context, buildId, cancellation);
        var rows = await context.TaskBuildEvents.Where(e => e.BuildId == buildId && e.Sequence > after)
            .OrderBy(e => e.Sequence).Take(limit).ToListAsync(cancellation);
        var events = rows.Select(TaskBuildReceipt.From).ToArray();
        await transaction.CommitAsync(cancellation);
        return new TaskBuildEventPage(events, events.Length == 0 ? after : events[^1].Sequence);
    }

    private async Task<TaskBuildSnapshot> ChangeAsync(string buildId, DateTimeOffset now, string kind,
        Func<AppDbContext, TaskBuild, Task<bool>> change, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var build = await FindAsync(context, buildId, cancellation);
        if (await change(context, build))
        {
            var previous = await context.TaskBuildEvents.Where(e => e.BuildId == buildId)
                .MaxAsync(e => (int?)e.Sequence, cancellation) ?? 0;
            context.TaskBuildEvents.Add(TaskBuildEvent.Create(build.Id, previous + 1, kind, now));
            await context.SaveChangesAsync(cancellation);
        }

        var result = await SnapshotAsync(context, build, cancellation);
        await transaction.CommitAsync(cancellation);
        return result;
    }

    private static async Task<TaskAgentContractPreview> PreviewAsync(AppDbContext context, ProjectId projectId,
        CancellationToken cancellation) =>
        TaskAgentContract.Preview(await RequireProjectAsync(context, projectId, cancellation),
            await EfDraftStore.LatestAsync(context, projectId, cancellation));

    private static async Task RequireCurrentAsync(AppDbContext context, TaskBuild build, CancellationToken cancellation)
    {
        TaskAgentContractPreview preview;
        try
        {
            preview = await PreviewAsync(context, build.ProjectId, cancellation);
        }
        catch (DomainException)
        {
            // A changed specification/model/manifest cannot authorize a saved scope.
            throw new DomainException(ErrorCode.SpecificationConflict);
        }

        build.RequireCurrent(preview);
    }

    private static async Task<Domain.Projects.Project> RequireProjectAsync(AppDbContext context, ProjectId projectId,
        CancellationToken cancellation) =>
        await EfProjectStore.FindAsync(context, projectId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);

    private static async Task<TaskBuild> FindAsync(AppDbContext context, string buildId, CancellationToken cancellation) =>
        await context.TaskBuilds.SingleOrDefaultAsync(b => b.Id == buildId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);

    private static async Task<TaskBuildSnapshot> SnapshotAsync(AppDbContext context, TaskBuild build, CancellationToken cancellation)
    {
        var events = await context.TaskBuildEvents.Where(e => e.BuildId == build.Id).OrderBy(e => e.Sequence).ToListAsync(cancellation);
        return new TaskBuildSnapshot(TaskBuildView.From(build), events.Select(TaskBuildReceipt.From).ToArray());
    }
}
