using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Reads a project's activity events after a sequence number (the outbox read side).</summary>
public static class ActivityEndpoints
{
    public sealed record ActivityEventView(long Sequence, string Kind, JsonElement Payload, DateTimeOffset CreatedUtc);

    public sealed record ActivityPage(IReadOnlyList<ActivityEventView> Events, long NextAfter);

    public static RouteGroupBuilder MapActivityEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/activity", async (string projectId, long? after, int? limit,
            IActivityReader reader, CancellationToken cancellation) =>
        {
            var start = Math.Max(0, after ?? 0);
            var events = await reader.ReadAfterAsync(ProjectId.Parse(projectId), start, limit ?? 100, cancellation);
            var views = events
                .Select(e => new ActivityEventView(e.Sequence, e.Kind, JsonDocument.Parse(e.PayloadJson).RootElement, e.CreatedUtc))
                .ToList();
            return Results.Ok(new ActivityPage(views, views.Count > 0 ? views[^1].Sequence : start));
        });
        return api;
    }
}
