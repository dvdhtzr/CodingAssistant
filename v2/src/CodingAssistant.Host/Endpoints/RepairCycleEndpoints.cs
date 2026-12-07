using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

public static class RepairCycleEndpoints
{
    public static RouteGroupBuilder MapRepairCycleEndpoints(this RouteGroupBuilder api)
    {
        const string cycles = "/projects/{projectId}/repair-cycles";
        api.MapPost(cycles, async (string projectId, RepairCycleRequest request, RepairCycleService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.AdmitAsync(ProjectId.Parse(projectId), request, cancellation)));

        api.MapGet(cycles, async (string projectId, RepairCycleService service, CancellationToken cancellation) =>
            Results.Ok(new { cycles = await service.ListAsync(ProjectId.Parse(projectId), cancellation) }));

        api.MapGet(cycles + "/latest", async (string projectId, RepairCycleService service, CancellationToken cancellation) =>
            Results.Ok(new { cycle = await service.LatestAsync(ProjectId.Parse(projectId), cancellation) }));

        api.MapGet(cycles + "/{cycleId}", async (string projectId, string cycleId, RepairCycleService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(ProjectId.Parse(projectId), cycleId, cancellation)));

        api.MapPost(cycles + "/{cycleId}/recheck", async (string projectId, string cycleId, RepairRecheckRequest request,
            RepairRecheckService service, CancellationToken cancellation) =>
            Results.Ok(await service.AdmitAsync(ProjectId.Parse(projectId), cycleId, request, cancellation)));

        api.MapGet(cycles + "/{cycleId}/recheck/latest", async (string projectId, string cycleId, RepairRecheckService service,
            CancellationToken cancellation) =>
            await service.LatestAsync(ProjectId.Parse(projectId), cycleId, cancellation) is { } recheck
                ? Results.Ok(recheck)
                : Results.NotFound());

        api.MapGet(cycles + "/{cycleId}/recheck/{recheckId}", async (string projectId, string recheckId, RepairRecheckService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(ProjectId.Parse(projectId), recheckId, cancellation)));

        api.MapPost(cycles + "/{cycleId}/resume-collaboration", async (string projectId, string cycleId,
            StartCollaborationRequest request, CollaborationService service, CancellationToken cancellation) =>
            Results.Ok(await service.AdmitAfterRepairAsync(ProjectId.Parse(projectId), cycleId, request, cancellation)));

        api.MapPost(cycles + "/{cycleId}/cancel", async (string projectId, string cycleId, RepairCycleService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.CancelAsync(ProjectId.Parse(projectId), cycleId, cancellation)));

        return api;
    }
}
