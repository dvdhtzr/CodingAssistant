using CodingAssistant.Application.Activity;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of the <c>activity_events</c> table.</summary>
internal sealed class EfActivityStore(IDbContextFactory<AppDbContext> contexts) : IActivityReader, IActivityWriter
{
    public const int MaxPage = 500;

    public async Task AppendAsync(ActivityEvent activity, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ActivityEvents.Add(activity);
        await context.SaveChangesAsync(cancellation);
    }

    public async Task<IReadOnlyList<ActivityEvent>> ReadAfterAsync(ProjectId projectId, long afterSequence, int limit,
        ActivityCategory? category, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var events = context.ActivityEvents.AsNoTracking()
            .Where(e => e.ProjectId == projectId && e.Sequence > afterSequence);
        if (category is { } only)
        {
            events = events.Where(e => e.Category == only);
        }

        return await events.OrderBy(e => e.Sequence).Take(Math.Clamp(limit, 1, MaxPage)).ToListAsync(cancellation);
    }

    public async Task<IReadOnlyList<ActivityEvent>> ReadKindsAsync(ProjectId projectId, IReadOnlyCollection<string> kinds,
        int limit, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.ActivityEvents.AsNoTracking()
            .Where(e => e.ProjectId == projectId && kinds.Contains(e.Kind))
            .OrderBy(e => e.Sequence)
            .Take(Math.Clamp(limit, 1, MaxPage))
            .ToListAsync(cancellation);
    }
}
