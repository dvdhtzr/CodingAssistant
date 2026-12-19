using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>M1 control-plane routes. No runtime or dispatch is available.</summary>
public static class M1ExecutionEndpoints
{
    public static RouteGroupBuilder MapM1ExecutionEndpoints(this RouteGroupBuilder api)
    {
        const string project = "/projects/{projectId}";
        const string run = "/runs/{runId}";

        api.MapPost(project + "/plans", async (string projectId, M1DraftPlanRequest request, M1IntentService service,
            CancellationToken cancellation) =>
        {
            var plan = await service.DraftAsync(ProjectId.Parse(projectId), request, cancellation);
            return Results.Json(plan, statusCode: StatusCodes.Status201Created);
        });

        api.MapPost(project + "/approvals", async (string projectId, M1ApprovePlanRequest request, M1IntentService service,
            CancellationToken cancellation) => Results.Ok(await service.ApproveAsync(ProjectId.Parse(projectId), request, cancellation)));

        api.MapPost(project + "/runs", async (string projectId, M1CreateIntentRequest request, M1IntentService service,
            CancellationToken cancellation) =>
        {
            var intent = await service.CreateAsync(ProjectId.Parse(projectId), request, cancellation);
            return Results.Created("/api/runs/" + intent.Id, intent);
        });

        api.MapGet(project + "/runs", async (string projectId, int? limit, M1IntentService service, CancellationToken cancellation) =>
            Results.Ok(await service.ListAsync(ProjectId.Parse(projectId), limit ?? 50, cancellation)));

        api.MapGet(run, async (string runId, M1IntentService service, CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(runId, cancellation)));

        api.MapGet(run + "/events", async (string runId, long? after, int? limit, M1IntentService service, CancellationToken cancellation) =>
            Results.Ok(await service.ReadEventsAsync(runId, after ?? 0, limit ?? 50, cancellation)));

        api.MapPost(run + "/cancel", async (string runId, M1IntentService service, CancellationToken cancellation) =>
            Results.Ok(await service.CancelAsync(runId, false, cancellation)));

        api.MapGet(run + "/execution-plan", async (string runId, M1IntentService service, CancellationToken cancellation) =>
            Results.Ok(await service.GetExecutionAsync(runId, cancellation)));

        api.MapPost(run + "/execution-plan", async (string runId, M1IntentService service, CancellationToken cancellation) =>
            Results.Ok(await service.PrepareAsync(runId, cancellation)));

        api.MapPost(run + "/execution-authorization", async (string runId, M1AuthorizeRequest request, M1IntentService service,
            CancellationToken cancellation) => Results.Ok(await service.AuthorizeAsync(runId, request, cancellation)));

        api.MapPost(run + "/execution-cancel", async (string runId, M1IntentService service, CancellationToken cancellation) =>
        {
            await service.CancelAsync(runId, true, cancellation);
            return Results.Ok(await service.GetExecutionAsync(runId, cancellation));
        });

        api.MapGet(run + "/result", async (string runId, M1IntentService service, CancellationToken cancellation) =>
            Results.Ok(await service.GetResultAsync(runId, cancellation)));

        api.MapPost(run + "/execution-recover", async (string runId, M1IntentService service, CancellationToken cancellation) =>
        {
            await service.RecoverAsync(runId, cancellation);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        });

        api.MapPost(run + "/start", async (string runId, M1IntentService service, CancellationToken cancellation) =>
        {
            await service.StartAsync(runId, cancellation);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        });

        return api;
    }
}
