using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Host.Activity;
using CodingAssistant.Host.Errors;

namespace CodingAssistant.Host.Endpoints;

/// <summary>
/// The project activity feed (replaces v1 <c>/api/tasks/{id}/engineering-activity</c>) and the
/// live HTTP request feed.
/// </summary>
public static class ActivityEndpoints
{
    public const int MaxLimit = 200;

    public sealed record ActivityEventView(long Sequence, string Kind, string Category, string Label, string Origin,
        string Actor, string? ToActor, string? ReferenceType, string? ReferenceId, long? ReferenceSequence,
        string? SourceSha256, string? Model, JsonElement Payload, DateTimeOffset CreatedUtc)
    {
        public static ActivityEventView From(ActivityEvent e) =>
            new(e.Sequence, e.Kind, e.Category.ToString(), e.Label, e.Origin.ToString(), e.Actor.ToString(),
                e.ToActor?.ToString(), e.ReferenceType, e.ReferenceId, e.ReferenceSequence, e.SourceSha256, e.Model,
                JsonDocument.Parse(e.PayloadJson).RootElement, e.CreatedUtc);
    }

    public sealed record ActivityPage(IReadOnlyList<ActivityEventView> Events, long NextAfter);

    public static RouteGroupBuilder MapActivityEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/activity", async (string projectId, long? after, int? limit, string? category,
            IActivityReader reader, ProjectService projects, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            var start = after ?? 0;
            var take = limit ?? 100;
            if (start < 0 || take is < 1 or > MaxLimit)
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            _ = await projects.GetAsync(id, cancellation);
            var events = await reader.ReadAfterAsync(id, start, take, ParseCategory(category), cancellation);
            var views = events.Select(ActivityEventView.From).ToList();
            return Results.Ok(new ActivityPage(views, views.Count > 0 ? views[^1].Sequence : start));
        }).WithName("V9ProjectActivity").Produces<ActivityPage>()
            .Produces<ErrorResults.ErrorView>(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResults.ErrorView>(StatusCodes.Status404NotFound);

        api.MapGet(HttpActivityMiddleware.ReadPath["/api".Length..], (long? after, int? limit, HttpActivityLedger ledger) =>
            Results.Ok(ledger.Read(after ?? 0, limit ?? 20)));

        return api;
    }

    private static ActivityCategory? ParseCategory(string? category) =>
        category is null ? null
        : Enum.TryParse<ActivityCategory>(category, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new DomainException(ErrorCode.InvalidInput);
}
