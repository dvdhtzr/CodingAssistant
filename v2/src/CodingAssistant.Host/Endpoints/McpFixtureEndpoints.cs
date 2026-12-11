using CodingAssistant.Application.Capabilities;
using CodingAssistant.Domain.Capabilities;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Owner-authenticated qualification-only workspace. No arbitrary server, tool or agent role in request.</summary>
public static class McpFixtureEndpoints
{
    public sealed record GrantRequest(string GrantId, string? Confirmation);
    public sealed record RevokeRequest(string GrantId, string ApprovalSha256, string? Confirmation);
    public sealed record InvocationRequest(string GrantId, string ApprovalSha256, string InvocationId, string? Confirmation);

    public static RouteGroupBuilder MapMcpFixtureEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/projects/{projectId}/mcp-fixture");
        group.MapGet("/grants", async (string projectId, IMcpFixtureGrantStore grants, CancellationToken cancellation) =>
            Results.Ok((await grants.ListAsync(ProjectId.Parse(projectId), cancellation)).Select(View)));

        group.MapPost("/grants/preview", async (string projectId, GrantRequest request, McpFixtureService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.PreviewAsync(ProjectId.Parse(projectId), request.GrantId, cancellation)));

        group.MapPost("/grants/approve", async (string projectId, GrantRequest request, McpFixtureService service,
            CancellationToken cancellation) =>
            Results.Ok(View(await service.ApproveAsync(ProjectId.Parse(projectId), request.GrantId, request.Confirmation, cancellation))));

        group.MapPost("/grants/revoke-preview", async (string projectId, RevokeRequest request,
            IMcpFixtureGrantStore grants, CancellationToken cancellation) =>
        {
            var grant = await grants.ReadAsync(ProjectId.Parse(projectId), request.GrantId, cancellation);
            grant.RequireApproval(request.ApprovalSha256);
            return Results.Ok(new { confirmation = grant.RevocationConfirmation() });
        });

        group.MapPost("/grants/revoke", async (string projectId, RevokeRequest request, IMcpFixtureGrantStore grants,
            CancellationToken cancellation) =>
        {
            await grants.RevokeAsync(ProjectId.Parse(projectId), request.GrantId, request.ApprovalSha256,
                request.Confirmation, cancellation);
            return Results.NoContent();
        });

        group.MapPost("/invocations/preview", async (string projectId, InvocationRequest request, McpFixtureService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.PreviewInvocationAsync(Invocation(projectId, request), cancellation)));

        group.MapPost("/invocations/run", async (string projectId, InvocationRequest request, McpFixtureService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.RunAsync(Invocation(projectId, request), request.Confirmation, cancellation)));

        return api;
    }

    private static McpFixtureInvocation Invocation(string projectId, InvocationRequest request) =>
        new(ProjectId.Parse(projectId), request.GrantId, request.ApprovalSha256, request.InvocationId);

    private static object View(McpCapabilityGrant grant) => new
    {
        grant.GrantId,
        endpoint = grant.Binding().Endpoint,
        role = grant.Binding().Role.ToString(),
        purpose = grant.Binding().Purpose,
        tool = McpFixtureProtocol.ToolName,
        schemaSha256 = McpFixtureProtocol.SchemaSha256,
        grant.Model,
        grant.ModelDigest,
        grant.ApprovalSha256,
        grant.ApprovedUtc,
        grant.RevokedUtc,
        state = grant.State.ToString(),
        grant.InvocationId,
        grant.InvocationSha256,
        grant.SelectionLeaseId,
        grant.SelectionSha256,
        grant.ArgumentSha256,
        grant.ResultSha256,
        grant.ContinuationLeaseId,
        grant.ContinuationSha256,
        grant.FinishedUtc,
    };
}
