using CodingAssistant.Domain.Activity;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// The only writer of the <c>activity_events</c> table. It adds to the caller's context, so an event is saved in the
/// same transaction as the change it describes. Events are never updated.
/// </summary>
internal static class ActivityLog
{
    internal static void Append(AppDbContext context, ActivityEvent activity) => context.ActivityEvents.Add(activity);

    internal static void Append(AppDbContext context, IEnumerable<ActivityEvent> activities) =>
        context.ActivityEvents.AddRange(activities);
}
