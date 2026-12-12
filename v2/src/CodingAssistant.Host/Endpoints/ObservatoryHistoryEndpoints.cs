using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

internal static class ObservatoryHistoryEndpoints
{
    public sealed record V9HistoryDetail(IReadOnlyList<ActivityEndpoints.ActivityEventView> Events, long Watermark, long? NextAfter);
    public static void MapObservatoryHistory(this RouteGroupBuilder api, bool allRoles)
    {
        api.MapGet("/projects/{projectId}/observatory/invocations", async (string projectId, string? prefix, long? watermark,
            long? before, int? limit, IObservatoryHistoryReader reader, IObservatoryRoleHistoryReader roles,
            ProjectService projects, CancellationToken cancellation) =>
        {
            var project = ProjectId.Parse(projectId);
            var take = limit ?? 25;
            if (take is < 1 or > 50 || watermark is < 0 || before is <= 0 ||
                (before is not null && (watermark is null || before > watermark)) ||
                (prefix is not null && (prefix.Length is < 1 or > HexId.Length ||
                    prefix.Any(c => c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')))))
            {
                throw new DomainException(ErrorCode.InvalidInput)
            .WithName("V9ObservationHistory").Produces<InvocationHistoryPage>();
            }

            _ = await projects.GetAsync(project, cancellation);
            return Results.Ok(allRoles
                ? await roles.ListAsync(project, prefix, watermark, before, take, cancellation)
                : await reader.ListAsync(project, prefix, watermark, before, take, cancellation));
        });

        api.MapGet("/projects/{projectId}/observatory/invocations/{invocationId}", async (string projectId,
            string invocationId, long watermark, long? after, int? limit, IObservatoryHistoryReader reader,
            IObservatoryRoleHistoryReader roles, ProjectService projects, CancellationToken cancellation) =>
        {
            var project = ProjectId.Parse(projectId);
            _ = HexId.Require(invocationId);
            var start = after ?? 0;
            var take = limit ?? 100;
            if (watermark < 0 || start < 0 || start > watermark || take is < 1 or > 200)
            {
                throw new DomainException(ErrorCode.InvalidInput)
            .WithName("V9ObservationDetail").Produces<V9HistoryDetail>();
            }

            _ = await projects.GetAsync(project, cancellation);
            var rows = allRoles
                ? await roles.ReadAsync(project, invocationId, watermark, start, take + 1, cancellation)
                : await reader.ReadAsync(project, invocationId, watermark, start, take + 1, cancellation);
            var views = rows.Take(take).Select(ActivityEndpoints.ActivityEventView.From).ToList();
            return Results.Ok(new V9HistoryDetail(views, watermark, rows.Count > take ? views[^1].Sequence : (long?)null));
        });
    }
}
