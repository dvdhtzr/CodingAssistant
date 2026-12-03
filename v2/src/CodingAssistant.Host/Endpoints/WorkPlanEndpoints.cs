using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

public static class WorkPlanEndpoints
{
    public static RouteGroupBuilder MapWorkPlanEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/work-plan", async (string projectId, IWorkPlanStore store,
            CancellationToken cancellation) =>
            Results.Ok(WorkPlanView.From(await store.CurrentAsync(ProjectId.Parse(projectId), cancellation))));

        api.MapPost("/projects/{projectId}/work-plan/reorganizations", async (string projectId,
            ReorganizeWorkPlanRequest request, WorkPlanService service, IWorkPlanStore store,
            CancellationToken cancellation) =>
        {
            var project = ProjectId.Parse(projectId);
            await service.ReorganizeAsync(project, request, cancellation);
            return Results.Ok(WorkPlanView.From(await store.CurrentAsync(project, cancellation)));
        });

        return api;
    }
}

/// <summary>The operational work graph as the owner and Technical Lead see it, with the binding it is checked against.</summary>
public sealed record WorkPlanView(int Revision, string PlanSha256, string SourceSha256, IReadOnlyList<WorkPlanPackage> Packages)
{
    public static WorkPlanView From(WorkPlanSnapshot snapshot) =>
        new(snapshot.Graph.Revision, snapshot.PlanSha256, snapshot.SourceSha256, snapshot.Graph.Packages);
}
