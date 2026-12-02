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

/// <summary>Owner of reads from the <c>activity_events</c> table.</summary>
internal sealed class EfActivityReader(IDbContextFactory<AppDbContext> contexts) : IActivityReader
{
    public const int MaxPage = 500;

    public async Task<IReadOnlyList<ActivityEvent>> ReadAfterAsync(ProjectId projectId, long afterSequence, int limit,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.ActivityEvents.AsNoTracking()
            .Where(e => e.ProjectId == projectId && e.Sequence > afterSequence)
            .OrderBy(e => e.Sequence)
            .Take(Math.Clamp(limit, 1, MaxPage))
            .ToListAsync(cancellation);
    }
}
