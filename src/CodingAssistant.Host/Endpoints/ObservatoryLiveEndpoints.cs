using CodingAssistant.Application.Observatory;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

internal static class ObservatoryLiveEndpoints
{
    internal static void MapObservatoryLive(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/observatory/live-rounds",
            async (string projectId, HttpContext http, ProjectService projects, LiveInferenceSnapshots snapshots,
                CancellationToken cancellation) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var project = ProjectId.Parse(projectId);
                _ = await projects.GetAsync(project, cancellation);
                return Results.Ok(new { rounds = snapshots.Read(project) });
            });
    }
}
