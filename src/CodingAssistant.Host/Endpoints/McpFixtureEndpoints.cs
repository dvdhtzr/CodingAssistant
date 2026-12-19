using CodingAssistant.Application.Capabilities;
using CodingAssistant.Domain.Capabilities;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Owner-authenticated qualification-only workspace. No arbitrary server, tool or agent role in request.</summary>
public static class McpFixtureEndpoints
{
    public sealed record GrantRequest(string GrantId, string? Confirmation);
    public sealed record McpRevokeRequest(string GrantId, string ApprovalSha256, string? Confirmation);
    public sealed record InvocationRequest(string GrantId, string ApprovalSha256, string InvocationId, string? Confirmation);
    public sealed record V9McpGrantView(string GrantId, string Endpoint, string Role, string Purpose, string Tool, string SchemaSha256,
        string Model, string ModelDigest, string ApprovalSha256, DateTimeOffset ApprovedUtc, DateTimeOffset? RevokedUtc,
        string State, string? InvocationId, string? InvocationSha256, string? SelectionLeaseId, string? SelectionSha256,
        string? ArgumentSha256, string? ResultSha256, string? ContinuationLeaseId, string? ContinuationSha256, DateTimeOffset? FinishedUtc);
    public sealed record V9McpConfirmation(string Confirmation);

    public static RouteGroupBuilder MapMcpFixtureEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/projects/{projectId}/mcp-fixture");
        group.MapGet("/grants", async (string projectId, IMcpFixtureGrantStore grants, CancellationToken cancellation) =>
            Results.Ok((await grants.ListAsync(ProjectId.Parse(projectId), cancellation)).Select(View)))
            .WithName("V9McpGrants").Produces<IEnumerable<V9McpGrantView>>();

        group.MapPost("/grants/preview", async (string projectId, GrantRequest request, McpFixtureService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.PreviewAsync(ProjectId.Parse(projectId), request.GrantId, cancellation)))
            .WithName("V9McpGrantPreview").Produces<McpGrantPreview>();

        group.MapPost("/grants/approve", async (string projectId, GrantRequest request, McpFixtureService service,
            CancellationToken cancellation) =>
            Results.Ok(View(await service.ApproveAsync(ProjectId.Parse(projectId), request.GrantId, request.Confirmation, cancellation))))
            .WithName("V9McpApprove").Produces<V9McpGrantView>();

        group.MapPost("/grants/revoke-preview", async (string projectId, McpRevokeRequest request,
            IMcpFixtureGrantStore grants, CancellationToken cancellation) =>
        {
            var grant = await grants.ReadAsync(ProjectId.Parse(projectId), request.GrantId, cancellation);
            grant.RequireApproval(request.ApprovalSha256);
            return Results.Ok(new V9McpConfirmation(grant.RevocationConfirmation()));
        })
            .WithName("V9McpRevokePreview").Produces<V9McpConfirmation>();

        group.MapPost("/grants/revoke", async (string projectId, McpRevokeRequest request, IMcpFixtureGrantStore grants,
            CancellationToken cancellation) =>
        {
            await grants.RevokeAsync(ProjectId.Parse(projectId), request.GrantId, request.ApprovalSha256,
                request.Confirmation, cancellation);
            return Results.NoContent();
        })
            .WithName("V9McpRevoke").Produces(StatusCodes.Status204NoContent);

        group.MapPost("/invocations/preview", async (string projectId, InvocationRequest request, McpFixtureService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.PreviewInvocationAsync(Invocation(projectId, request), cancellation)))
            .WithName("V9McpInvocationPreview").Produces<McpInvocationPreview>();

        group.MapPost("/invocations/run", async (string projectId, InvocationRequest request, McpFixtureService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.RunAsync(Invocation(projectId, request), request.Confirmation, cancellation)))
            .WithName("V9McpInvoke").Produces<McpInvocationResult>();

        return api;
    }

    private static McpFixtureInvocation Invocation(string projectId, InvocationRequest request) =>
        new(ProjectId.Parse(projectId), request.GrantId, request.ApprovalSha256, request.InvocationId);

    private static V9McpGrantView View(McpCapabilityGrant grant) => new(
        grant.GrantId, grant.Binding().Endpoint, grant.Binding().Role.ToString(), grant.Binding().Purpose,
        McpFixtureProtocol.ToolName, McpFixtureProtocol.SchemaSha256, grant.Model, grant.ModelDigest,
        grant.ApprovalSha256, grant.ApprovedUtc, grant.RevokedUtc, grant.State.ToString(), grant.InvocationId,
        grant.InvocationSha256, grant.SelectionLeaseId, grant.SelectionSha256, grant.ArgumentSha256,
        grant.ResultSha256, grant.ContinuationLeaseId, grant.ContinuationSha256, grant.FinishedUtc);
}
