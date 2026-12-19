using CodingAssistant.Application.Inference;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Local models, per-role model choice, inference capacity and leases.</summary>
public static class InferenceEndpoints
{
    public sealed record LocalModelsView(IReadOnlyList<string> Models);

    public sealed record RoleModelsView(IReadOnlyList<RoleModelView> Agents);

    public sealed record InferenceLeasesView(IReadOnlyList<InferenceLeaseView> Leases);

    public sealed record SetRoleModelRequest(string? Model);

    public sealed record RoleModelView(string Role, string Model, bool Overridden, string Source)
    {
        public static RoleModelView From(RoleModelSelection selection) =>
            new(selection.Role.ToString(), selection.Model, selection.Overridden, selection.Source);
    }

    public sealed record InferenceLeaseView(string Id, string Role, string ReferenceId, string? SourceSha256, string Model,
        string State, DateTimeOffset StartedUtc, DateTimeOffset? FinishedUtc, string? ModelDigest, string? ResponseSha256)
    {
        public string ReferenceSha256 => Sha256Hex.Of(ReferenceId).Value;

        public static InferenceLeaseView From(InferenceLease lease) =>
            new(lease.Id, lease.Role.ToString(), lease.ReferenceId, lease.SourceSha256, lease.Model, lease.State.ToString(),
                lease.StartedUtc, lease.FinishedUtc, lease.ModelDigest, lease.ResponseSha256);
    }

    public static RouteGroupBuilder MapInferenceEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/models", async (IModelCatalog catalog, CancellationToken cancellation) =>
            Results.Ok(new LocalModelsView(await catalog.ListAsync(cancellation))))
            .WithName("V9LocalModels").Produces<LocalModelsView>();

        api.MapGet("/inference/capacity", (InferenceScheduler scheduler) => Results.Ok(scheduler.Snapshot()));

        api.MapGet("/projects/{projectId}/agent-models", async (string projectId, RoleModelService models,
            CancellationToken cancellation) =>
            Results.Ok(new RoleModelsView([.. (await models.ReadAsync(ProjectId.Parse(projectId), cancellation)).Select(RoleModelView.From)])))
            .WithName("V9RoleModels").Produces<RoleModelsView>();

        api.MapPut("/projects/{projectId}/agent-models/{role}", async (string projectId, string role,
            SetRoleModelRequest request, RoleModelService models, CancellationToken cancellation) =>
            Results.Ok(RoleModelView.From(
                await models.SetAsync(ProjectId.Parse(projectId), role, request.Model, cancellation))));

        api.MapGet("/projects/{projectId}/inference-leases", async (string projectId, int? limit,
            IInferenceLeaseStore leases, Application.Projects.ProjectService projects, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            _ = await projects.GetAsync(id, cancellation);
            var page = await leases.ListAsync(id, limit ?? 100, cancellation);
            return Results.Ok(new InferenceLeasesView([.. page.Select(InferenceLeaseView.From)]));
        }).WithName("V9InferenceLeases").Produces<InferenceLeasesView>();

        return api;
    }
}
