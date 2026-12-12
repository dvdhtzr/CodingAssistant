using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

public static class WorkPlanEndpoints
{
    public static RouteGroupBuilder MapWorkPlanEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/adaptive-work-plan", async (string projectId, IAdaptiveWorkPlanEvidenceReader reader,
            CancellationToken cancellation) =>
            Results.Ok(await reader.ReadAsync(ProjectId.Parse(projectId), cancellation)))
            .WithName("V9AdaptiveWorkPlan").Produces<AdaptiveWorkPlanEvidence>();

        api.MapGet("/projects/{projectId}/work-plan", async (string projectId, IWorkPlanStore store,
            CancellationToken cancellation) =>
            Results.Ok(WorkPlanView.From(await store.CurrentAsync(ProjectId.Parse(projectId), cancellation))))
            .WithName("V9WorkPlan").Produces<WorkPlanView>();

        // A reorganization is only ever proposed by the Technical Lead through /work-plan/proposals. There is
        // deliberately no route that accepts reorganization text from the caller.

        api.MapPost("/projects/{projectId}/work-plan/proposals", async (string projectId, ProposeWorkPlanBody body,
            WorkPlanService service, IWorkPlanStore store, RoleModelService roleModels, CancellationToken cancellation) =>
        {
            var project = ProjectId.Parse(projectId);
            // The project's installed Technical Lead model, as planning uses; never the caller's and never substituted.
            var model = await roleModels.InstalledAsync(project, AgentRole.TechnicalLead, cancellation);
            await service.ProposeAndApplyAsync(project, new ProposeWorkPlanRequest(model, body.PolicyRevision,
                body.PolicySha256, body.ExpectedSourceSha256, body.ExpectedPlanSha256), cancellation);
            return Results.Ok(WorkPlanView.From(await store.CurrentAsync(project, cancellation)));
        })
            .WithName("V9ProposeWorkPlan").Produces<WorkPlanView>();

        return api;
    }
}

/// <summary>The owner-authorized body of a Technical Lead proposal. The model is the project's Technical Lead model, never taken from the caller.</summary>
public sealed record ProposeWorkPlanBody(int PolicyRevision, string PolicySha256, string ExpectedSourceSha256, string ExpectedPlanSha256);

/// <summary>The operational work graph as the owner and Technical Lead see it, with the binding it is checked against.</summary>
public sealed record WorkPlanView(int Revision, string PlanSha256, string SourceSha256, IReadOnlyList<WorkPlanPackage> Packages)
{
    public static WorkPlanView From(WorkPlanSnapshot snapshot) =>
        new(snapshot.Graph.Revision, snapshot.PlanSha256, snapshot.SourceSha256, snapshot.Graph.Packages);
}
