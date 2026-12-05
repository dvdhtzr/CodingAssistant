using CodingAssistant.Application.Projects;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

internal static class ObservatoryRecordingEndpoints
{
    public static void MapObservatoryRecording(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/observatory/recording", async (string projectId,
            ProjectService projects, HttpContext http, CancellationToken cancellation) =>
        {
            var project = ProjectId.Parse(projectId);
            _ = await projects.GetAsync(project, cancellation);
            var policy = RecordingPolicy.Default(project);
            http.Response.Headers.CacheControl = "no-store";
            // Qualification is deliberately not a configuration switch in this checkpoint.
            // No policy mutation or content collection/readback route exists.
            return Results.Ok(new
            {
                projectId = project.Value,
                revision = policy.Revision,
                level = policy.Level.ToString(),
                protectedCaptureQualified = false,
                protectedCaptureAvailable = false,
                reason = "SecurityQualificationPending",
            });
        });
    }
}
