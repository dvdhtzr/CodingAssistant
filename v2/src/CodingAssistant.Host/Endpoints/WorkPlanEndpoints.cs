using CodingAssistant.Application.Inference;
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

        api.MapPost("/projects/{projectId}/work-plan/proposals", async (string projectId, ProposeWorkPlanBody body,
            WorkPlanService service, IWorkPlanStore store, ModelDefaults models, CancellationToken cancellation) =>
        {
            var project = ProjectId.Parse(projectId);
            await service.ProposeAndApplyAsync(project, new ProposeWorkPlanRequest(models.Interview, body.PolicyRevision,
                body.PolicySha256, body.ExpectedSourceSha256, body.ExpectedPlanSha256), cancellation);
            return Results.Ok(WorkPlanView.From(await store.CurrentAsync(project, cancellation)));
        });

        return api;
    }
}

/// <summary>The owner-authorized body of a Technical Lead proposal. The model is host-chosen, never taken from the caller.</summary>
public sealed record ProposeWorkPlanBody(int PolicyRevision, string PolicySha256, string ExpectedSourceSha256, string ExpectedPlanSha256);

/// <summary>The operational work graph as the owner and Technical Lead see it, with the binding it is checked against.</summary>
public sealed record WorkPlanView(int Revision, string PlanSha256, string SourceSha256, IReadOnlyList<WorkPlanPackage> Packages)
{
    public static WorkPlanView From(WorkPlanSnapshot snapshot) =>
        new(snapshot.Graph.Revision, snapshot.PlanSha256, snapshot.SourceSha256, snapshot.Graph.Packages);
}
