using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.CoordinationWorkflows;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Changes jobs for the job runner. Each call uses its own context and transaction. Stores that admit a job inside
/// their own transaction use <see cref="JobTable"/>.
/// </summary>
internal sealed class EfJobStore(IDbContextFactory<AppDbContext> contexts) : IJobStore
{
    public async Task AddAsync(Job job, ActivityEvent? activity, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        JobTable.Add(context, job);
        if (activity is not null)
        {
            ActivityLog.Append(context, activity);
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
        // Only coordinated terminal outcomes need this explicit shared transaction.
        // The normal job store path and its existing atomic SaveChanges are unchanged.
        var terminal = job.IsTerminal || job.State == JobState.Interrupted;
        var coordinated = terminal && (job.Kind == CoordinationPlanningJob.JobKind ||
            (job.Kind == CoordinationRepairJob.JobKind || job.Kind == EngineeringService.JobKind ||
                job.Kind is "review.lead" or "review.qa") &&
            await context.CoordinationIntents.AnyAsync(i =>
                i.JobId == job.Id.Value, cancellation));
        await using var transaction = coordinated
            ? await context.Database.BeginTransactionAsync(cancellation) : null;
        context.Jobs.Update(job);
        if (transaction is not null)
        {
            await EfCoordinationJobOutcome.ApplyAsync(context, job, cancellation);
        }
        if (activity is not null)
        {
            ActivityLog.Append(context, activity);
        }

        await context.SaveChangesAsync(cancellation);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellation);
        }
    }

    public async Task<bool> EndNextStepAsync(JobId id, JobNextStep result, ActivityEvent? activity,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        if (await context.Jobs.SingleOrDefaultAsync(j => j.Id == id, cancellation) is not { NextStep: JobNextStep.Pending } job)
        {
            return false; // Startup recovery already recorded it, or the job is gone.
        }

        job.EndNextStep(result);
        if (activity is not null)
        {
            ActivityLog.Append(context, activity);
        }

        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return true;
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

        foreach (var job in await context.Jobs.Where(j => j.NextStep == JobNextStep.Pending).ToListAsync(cancellation))
        {
            job.EndNextStep(JobNextStep.Stopped);
            if (JobActivity.NextStepStopped(job, "RESTART", now) is { } activity)
            {
                ActivityLog.Append(context, activity);
            }
        }

        await context.SaveChangesAsync(cancellation);
        return unfinished.Count;
    }
}
