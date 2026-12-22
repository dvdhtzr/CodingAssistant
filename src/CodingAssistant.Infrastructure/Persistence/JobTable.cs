using System.Text.Json;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Writes to the <c>jobs</c> table inside the caller's transaction, for stores that admit a job together with their own
/// records. After admission only <see cref="EfJobStore"/> changes a job, on behalf of the job runner.
/// </summary>
internal static class JobTable
{
    /// <summary>Adds a job whose admission is recorded by the caller's own records, not in the project history.</summary>
    internal static void Add(AppDbContext context, Job job) => context.Jobs.Add(job);

    /// <summary>Adds a job and its <c>JobQueued</c> event.</summary>
    internal static void AddQueued(AppDbContext context, Job job, DateTimeOffset now)
    {
        Add(context, job);
        ActivityLog.Append(context, ActivityEvent.Create(job.ProjectId!.Value, "JobQueued", now,
            new ActivityDetails(ReferenceType: "Job", ReferenceId: job.Id.Value,
                PayloadJson: JsonSerializer.Serialize(new { kind = job.Kind, attempt = job.Attempt }))));
    }

    /// <summary>True if the project has a Queued, Admitted or Running job, or a pending next step.</summary>
    internal static Task<bool> HasUnfinishedAsync(AppDbContext context, ProjectId projectId, CancellationToken cancellation) =>
        context.Jobs.AnyAsync(j => j.ProjectId == projectId &&
            (j.State == JobState.Queued || j.State == JobState.Admitted || j.State == JobState.Running ||
                j.NextStep == JobNextStep.Pending), cancellation);

    /// <summary>Deletes a project's jobs of the given kinds, except the named ones. Only for a workflow reset.</summary>
    internal static Task<int> DeleteAsync(AppDbContext context, ProjectId project, IReadOnlyCollection<string> kinds,
        IReadOnlyCollection<JobId> except, CancellationToken cancellation) =>
        context.Jobs.Where(j => j.ProjectId == project && kinds.Contains(j.Kind) && !except.Contains(j.Id))
            .ExecuteDeleteAsync(cancellation);
}
