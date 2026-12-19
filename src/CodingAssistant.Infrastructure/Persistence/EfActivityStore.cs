using CodingAssistant.Application.Activity;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of the <c>activity_events</c> table.</summary>
internal sealed class EfActivityStore(IDbContextFactory<AppDbContext> contexts) : IActivityReader, IActivityWriter, IObservatoryHistoryReader, IObservatoryRoleHistoryReader, IObservatoryObservationPairWriter, IObservatoryObservationBatchWriter
{
    public const int MaxPage = 500;

    public async Task AppendAsync(ActivityEvent activity, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ActivityEvents.Add(activity);
        await context.SaveChangesAsync(cancellation);
    }

    public async Task AppendPairAsync(ActivityEvent first, ActivityEvent second, CancellationToken cancellation)
    {
        if (first.Kind != "ObservatoryInvocationObserved" || second.Kind != first.Kind ||
            first.ReferenceType != "ObservatoryInvocation" || second.ReferenceType != first.ReferenceType ||
            first.ProjectId != second.ProjectId || first.ReferenceId is null || first.ReferenceId != second.ReferenceId ||
            ReferenceEquals(first, second) || first.Sequence != 0 || second.Sequence != 0)
        {
            throw new ArgumentException("Expected two new observations of the same invocation.");
        }

        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ActivityEvents.AddRange(first, second);
        await context.SaveChangesAsync(cancellation);
    }

    public async Task AppendBatchAsync(IReadOnlyList<ActivityEvent> observations, CancellationToken cancellation)
    {
        if (observations.Count is < 2 or > 3)
        {
            throw new ArgumentException("Expected two or three adjacent observations.");
        }

        var first = observations[0];
        if (first.ReferenceId is null || observations.Distinct().Count() != observations.Count ||
            observations.Any(row => row.Kind != "ObservatoryInvocationObserved" ||
                row.ReferenceType != "ObservatoryInvocation" || row.Origin != ActivityOrigin.HostObservation ||
                row.ProjectId != first.ProjectId || row.ReferenceId != first.ReferenceId ||
                row.Actor != first.Actor || row.Model != first.Model || row.SourceSha256 != first.SourceSha256 ||
                row.Sequence != 0))
        {
            throw new ArgumentException("Expected new observations of one exact invocation.");
        }

        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ActivityEvents.AddRange(observations);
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

    public Task<InvocationHistoryPage> ListAsync(ProjectId project, string? prefix, long? watermark,
        long? before, int limit, CancellationToken cancellation) =>
        ListCoreAsync(project, prefix, watermark, before, limit, false, cancellation);

    Task<InvocationHistoryPage> IObservatoryRoleHistoryReader.ListAsync(ProjectId project, string? prefix, long? watermark,
        long? before, int limit, CancellationToken cancellation) =>
        ListCoreAsync(project, prefix, watermark, before, limit, true, cancellation);

    private async Task<InvocationHistoryPage> ListCoreAsync(ProjectId project, string? prefix, long? watermark,
        long? before, int limit, bool allRoles, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var query = Observations(context, project, allRoles);
        var upper = watermark ?? await query.MaxAsync(e => (long?)e.Sequence, cancellation) ?? 0;
        query = query.Where(e => e.Sequence <= upper);
        if (prefix is not null)
        {
            query = query.Where(e => e.ReferenceId!.StartsWith(prefix));
        }

        var groups = query.GroupBy(e => e.ReferenceId)
            .Select(g => new
            {
                InvocationId = g.Key!,
                FirstSequence = g.Min(e => e.Sequence),
                LastSequence = g.Max(e => e.Sequence),
                ObservationCount = g.Count(),
            });
        if (before is { } cursor)
        {
            groups = groups.Where(g => g.LastSequence < cursor);
        }

        var take = Math.Clamp(limit, 1, 50);
        var rows = await groups.OrderByDescending(g => g.LastSequence).Take(take + 1).ToListAsync(cancellation);
        return new InvocationHistoryPage(upper,
            rows.Take(take).Select(row => new InvocationHistoryEntry(row.InvocationId, row.FirstSequence,
                row.LastSequence, row.ObservationCount)).ToArray(), rows.Count > take ? rows[take - 1].LastSequence : null);
    }

    public Task<IReadOnlyList<ActivityEvent>> ReadAsync(ProjectId project, string invocationId, long watermark,
        long after, int limit, CancellationToken cancellation) =>
        ReadCoreAsync(project, invocationId, watermark, after, limit, false, cancellation);

    Task<IReadOnlyList<ActivityEvent>> IObservatoryRoleHistoryReader.ReadAsync(ProjectId project, string invocationId, long watermark,
        long after, int limit, CancellationToken cancellation) =>
        ReadCoreAsync(project, invocationId, watermark, after, limit, true, cancellation);

    private async Task<IReadOnlyList<ActivityEvent>> ReadCoreAsync(ProjectId project, string invocationId, long watermark,
        long after, int limit, bool allRoles, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await Observations(context, project, allRoles)
            .Where(e => e.ReferenceId == invocationId && e.Sequence > after && e.Sequence <= watermark)
            .OrderBy(e => e.Sequence).Take(Math.Clamp(limit, 1, 201)).ToListAsync(cancellation);
    }

    private static IQueryable<ActivityEvent> Observations(AppDbContext context, ProjectId project, bool allRoles) =>
        context.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == project &&
            e.Kind == "ObservatoryInvocationObserved" && e.ReferenceType == "ObservatoryInvocation" &&
            e.Origin == ActivityOrigin.HostObservation &&
            (e.Actor == ActivityActor.SoftwareEngineer || (allRoles &&
                (e.Actor == ActivityActor.ProductOwner || e.Actor == ActivityActor.SolutionArchitect ||
                    e.Actor == ActivityActor.TechnicalLead || e.Actor == ActivityActor.LeadSoftwareEngineer ||
                    e.Actor == ActivityActor.QaEngineer))) &&
            e.ReferenceId != null && e.ReferenceId.Length == HexId.Length);
}
