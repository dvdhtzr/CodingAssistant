using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of the <c>jobs</c> table. Each call uses its own context and transaction.</summary>
internal sealed class EfJobStore(IDbContextFactory<AppDbContext> contexts) : IJobStore
{
    public async Task AddAsync(Job job, ActivityEvent? activity, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.Jobs.Add(job);
        if (activity is not null)
        {
            context.ActivityEvents.Add(activity);
        }

        await context.SaveChangesAsync(cancellation);
    }

    public async Task<Job?> FindAsync(JobId id, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, cancellation);
    }

    public async Task SaveAsync(Job job, ActivityEvent? activity, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.Jobs.Update(job);
        if (activity is not null)
        {
            context.ActivityEvents.Add(activity);
        }

        await context.SaveChangesAsync(cancellation);
    }

    public async Task<bool> HasUnfinishedAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.Jobs.AnyAsync(j => j.ProjectId == projectId &&
            (j.State == JobState.Queued || j.State == JobState.Admitted || j.State == JobState.Running), cancellation);
    }

    public async Task<int> InterruptUnfinishedAsync(DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var unfinished = await context.Jobs
            .Where(j => j.State == JobState.Queued || j.State == JobState.Admitted || j.State == JobState.Running)
            .ToListAsync(cancellation);
        foreach (var job in unfinished)
        {
            job.Interrupt(now);
        }

        await context.SaveChangesAsync(cancellation);
        return unfinished.Count;
    }
}
