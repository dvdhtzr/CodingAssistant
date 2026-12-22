using CodingAssistant.Application.Projects;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Host.Errors;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Project create/list/get/delete (v1 <c>/api/tasks</c>).</summary>
public static class ProjectEndpoints
{
    public sealed record ProjectView(string Id, string Title, string Objective, DateTimeOffset CreatedUtc, int Revision)
    {
        public static ProjectView From(Project project) =>
            new(project.Id.Value, project.Title, project.Objective, project.CreatedUtc, project.Revision);
    }

    public sealed record ResetWorkflowResult(bool Reset, string? Scope);

    public static RouteGroupBuilder MapProjectEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/projects", async (int? limit, ProjectService projects, CancellationToken cancellation) =>
            Results.Ok((await projects.ListAsync(limit, cancellation)).Select(ProjectView.From)))
            .WithName("V9ListProjects").Produces<ProjectView[]>()
            .Produces<ErrorResults.ErrorView>(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status401Unauthorized);

        api.MapPost("/projects", async (CreateProjectRequest request, ProjectService projects,
            CancellationToken cancellation) =>
        {
            var project = await projects.CreateAsync(request, cancellation);
            return Results.Created($"/api/projects/{project.Id}", ProjectView.From(project));
        }).WithName("V9CreateProject").Produces<ProjectView>(StatusCodes.Status201Created)
            .Produces<ErrorResults.ErrorView>(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResults.ErrorView>(StatusCodes.Status409Conflict);

        api.MapGet("/projects/{projectId}", async (string projectId, ProjectService projects,
            CancellationToken cancellation) =>
            Results.Ok(ProjectView.From(await projects.GetAsync(ProjectId.Parse(projectId), cancellation))))
            .WithName("V9GetProject").Produces<ProjectView>()
            .Produces<ErrorResults.ErrorView>(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResults.ErrorView>(StatusCodes.Status404NotFound);

        api.MapDelete("/projects/{projectId}", async (string projectId, ProjectService projects,
            CancellationToken cancellation) =>
        {
            await projects.DeleteAsync(ProjectId.Parse(projectId), cancellation);
            return Results.NoContent();
        }).WithName("V9DeleteProject").Produces(StatusCodes.Status204NoContent)
            .Produces<ErrorResults.ErrorView>(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResults.ErrorView>(StatusCodes.Status404NotFound).Produces<ErrorResults.ErrorView>(StatusCodes.Status409Conflict);

        api.MapPost("/projects/{projectId}/workflow-reset", async (string projectId, ResetWorkflowRequest request,
            ProjectService projects, CancellationToken cancellation) =>
        {
            await projects.ResetAsync(ProjectId.Parse(projectId), request, cancellation);
            return Results.Ok(new ResetWorkflowResult(true, request.Scope));
        }).WithName("V9ResetWorkflow").Produces<ResetWorkflowResult>()
            .Produces<ErrorResults.ErrorView>(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResults.ErrorView>(StatusCodes.Status404NotFound).Produces<ErrorResults.ErrorView>(StatusCodes.Status409Conflict);

        return api;
    }
}
