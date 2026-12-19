using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

public static class RepairCycleEndpoints
{
    public sealed record RepairCyclesView(IReadOnlyList<RepairCycleView> Cycles);

    public sealed record LatestCycleView(RepairCycleView? Cycle);

    public static RouteGroupBuilder MapRepairCycleEndpoints(this RouteGroupBuilder api)
    {
        const string cycles = "/projects/{projectId}/repair-cycles";
        api.MapPost(cycles, async (string projectId, RepairCycleRequest request, RepairCycleService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.AdmitAsync(ProjectId.Parse(projectId), request, cancellation)))
            .WithName("V9StartRepairCycle").Produces<RepairCycleView>();

        api.MapGet(cycles, async (string projectId, RepairCycleService service, CancellationToken cancellation) =>
            Results.Ok(new RepairCyclesView(await service.ListAsync(ProjectId.Parse(projectId), cancellation))))
            .WithName("V9RepairCycles").Produces<RepairCyclesView>();

        api.MapGet(cycles + "/latest", async (string projectId, RepairCycleService service, CancellationToken cancellation) =>
            Results.Ok(new LatestCycleView(await service.LatestAsync(ProjectId.Parse(projectId), cancellation))))
            .WithName("V9LatestRepairCycle").Produces<LatestCycleView>();

        api.MapGet(cycles + "/{cycleId}", async (string projectId, string cycleId, RepairCycleService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(ProjectId.Parse(projectId), cycleId, cancellation)))
            .WithName("V9RepairCycle").Produces<RepairCycleView>();

        api.MapGet(cycles + "/{cycleId}/staged-successor-preview", async (string projectId, string cycleId,
            RepairCycleService service, CancellationToken cancellation) =>
            Results.Ok(await service.PreviewStagedSuccessorAsync(ProjectId.Parse(projectId), cycleId, cancellation)))
            .WithName("V9StagedSuccessorPreview").Produces<StagedSuccessorPreview>();

        api.MapPost(cycles + "/{cycleId}/recheck", async (string projectId, string cycleId, RepairRecheckRequest request,
            RepairRecheckService service, CancellationToken cancellation) =>
            Results.Ok(await service.AdmitAsync(ProjectId.Parse(projectId), cycleId, request, cancellation)))
            .WithName("V9StartRecheck").Produces<RepairRecheckJobView>();

        api.MapGet(cycles + "/{cycleId}/recheck/latest", async (string projectId, string cycleId, RepairRecheckService service,
            CancellationToken cancellation) =>
            await service.LatestAsync(ProjectId.Parse(projectId), cycleId, cancellation) is { } recheck
                ? Results.Ok(recheck)
                : Results.NotFound())
            .WithName("V9LatestRecheck").Produces<RepairRecheckJobView>();

        api.MapGet(cycles + "/{cycleId}/recheck/{recheckId}", async (string projectId, string cycleId, string recheckId,
            RepairRecheckService service, CancellationToken cancellation) =>
        {
            var cycle = JobId.Parse(cycleId);
            var recheck = await service.GetAsync(ProjectId.Parse(projectId), recheckId, cancellation);
            return recheck.CycleId == cycle.Value ? Results.Ok(recheck) : Results.NotFound();
        }).WithName("V9HistoricalRecheck").Produces<RepairRecheckJobView>();

        api.MapPost(cycles + "/{cycleId}/resume-collaboration", async (string projectId, string cycleId,
            StartCollaborationRequest request, CollaborationService service, CancellationToken cancellation) =>
            Results.Ok(await service.AdmitAfterRepairAsync(ProjectId.Parse(projectId), cycleId, request, cancellation)))
            .WithName("V9ResumeCollaborationAfterRepair").Produces<CollaborationView>();

        api.MapPost(cycles + "/{cycleId}/cancel", async (string projectId, string cycleId, RepairCycleService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.CancelAsync(ProjectId.Parse(projectId), cycleId, cancellation)))
            .WithName("V9CancelRepairCycle").Produces<RepairCycleView>();

        return api;
    }
}
