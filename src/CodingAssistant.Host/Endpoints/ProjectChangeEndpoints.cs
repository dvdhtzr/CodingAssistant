using CodingAssistant.Application.Changes;
using CodingAssistant.Domain.Changes;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Changes to an imported commit: the owner describes one, reads the proposed patch and downloads it.</summary>
public static class ProjectChangeEndpoints
{
    /// <summary><c>Patch</c> is there once the edits fit the commit. It is a proposal that nobody has run.</summary>
    public sealed record V9ProjectChange(string Id, string SourceRevision, string Request, string Status, string? ErrorCode, string Model,
        string? Summary, string? Patch, string? PatchSha256, string CreatedUtc);

    public sealed record V9ProjectChangePage(string ImportId, IReadOnlyList<V9ProjectChange> Changes);

    public static RouteGroupBuilder MapProjectChangeEndpoints(this RouteGroupBuilder api)
    {
        const string changes = "/projects/{projectId}/atlas-imports/{importId}/changes";

        api.MapGet(changes, async (string projectId, string importId, ProjectChangeService service, CancellationToken cancellation) =>
            Results.Ok(View(importId, await service.ListAsync(ProjectId.Parse(projectId), importId, cancellation))))
            .WithName("V9ProjectChanges").Produces<V9ProjectChangePage>();

        api.MapPost(changes, async (string projectId, string importId, StartProjectChangeRequest request, ProjectChangeService service,
            CancellationToken cancellation) =>
            Results.Ok(View(importId, await service.StartAsync(ProjectId.Parse(projectId), importId, request, cancellation))))
            .WithName("V9StartProjectChange").Produces<V9ProjectChangePage>();

        api.MapPost(changes + "/{changeId}/cancel", async (string projectId, string importId, string changeId, ProjectChangeService service,
            CancellationToken cancellation) =>
            Results.Ok(View(importId, await service.CancelAsync(ProjectId.Parse(projectId), importId, changeId, cancellation))))
            .WithName("V9CancelProjectChange").Produces<V9ProjectChangePage>();

        return api;
    }

    private static V9ProjectChangePage View(string importId, IReadOnlyList<ProjectChange> changes) => new(importId, [.. changes.Select(c => new V9ProjectChange(c.Id,
        c.SourceRevision, c.Request, c.Status.ToString(), c.ErrorCode, c.Model, c.Summary, c.Patch, c.PatchSha256,
        c.CreatedUtc.UtcDateTime.ToString("O")))]);
}
