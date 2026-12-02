using CodingAssistant.Application.Drafts;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Read-only contract previews and durable, non-executable M1 scope preparation.</summary>
public static class TaskBuildEndpoints
{
    public static RouteGroupBuilder MapTaskBuildEndpoints(this RouteGroupBuilder api)
    {
        const string preview = "/projects/{projectId}/agent-contract-preview";
        const string projectBuild = "/projects/{projectId}/task-build";
        const string build = "/task-builds/{buildId}";

        api.MapGet(preview, async (string projectId, TaskBuildService service, CancellationToken cancellation) =>
            Results.Ok(await service.PreviewAsync(ProjectId.Parse(projectId), cancellation)));

        api.MapGet(preview + "/json", async (string projectId, TaskBuildService service, CancellationToken cancellation) =>
            Results.File(TaskAgentContract.Export(await service.PreviewAsync(ProjectId.Parse(projectId), cancellation)),
                "application/json", "codingassistant-agent-contract.json"));

        api.MapGet(projectBuild, async (string projectId, TaskBuildService service, CancellationToken cancellation) =>
        {
            var snapshot = await service.LatestAsync(ProjectId.Parse(projectId), cancellation);
            return Results.Ok(new { available = snapshot is not null, snapshot });
        });

        api.MapPost(projectBuild, async (string projectId, PrepareTaskBuildRequest request, TaskBuildService service,
            CancellationToken cancellation) =>
        {
            var snapshot = await service.PrepareAsync(ProjectId.Parse(projectId), request, cancellation);
            return Results.Created($"/api/task-builds/{snapshot.Build.Id}", snapshot);
        });

        api.MapGet(build, async (string buildId, TaskBuildService service, CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(buildId, cancellation)));

        api.MapGet(build + "/events", async (string buildId, int? after, int? limit, TaskBuildService service, CancellationToken cancellation) =>
            Results.Ok(await service.ReadEventsAsync(buildId, after ?? 0, limit ?? 50, cancellation)));

        api.MapPost(build + "/scope-acknowledgement", async (string buildId, AcknowledgeTaskBuildRequest request,
            TaskBuildService service, CancellationToken cancellation) =>
            Results.Ok(await service.AcknowledgeAsync(buildId, request, cancellation)));

        api.MapPost(build + "/cancel", async (string buildId, TaskBuildService service, CancellationToken cancellation) =>
            Results.Ok(await service.CancelAsync(buildId, cancellation)));

        api.MapPost(build + "/start", async (string buildId, TaskBuildService service, CancellationToken cancellation) =>
        {
            await service.StartAsync(buildId, cancellation);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        });

        return api;
    }
}
