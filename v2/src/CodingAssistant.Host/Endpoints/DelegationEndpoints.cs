using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Delegation;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Owner-only delegation policy management (v1 <c>engineering-delegation</c>). Nothing here starts work.</summary>
public static class DelegationEndpoints
{
    public sealed record PolicyReadView(PolicyView? Policy);

    public sealed record PolicyHistoryView(IReadOnlyList<PolicyView> History);

    public sealed record AuthorizationReadView(TeamAuthorizationEvidence Authorization);

    public sealed record PolicyView(string ProjectId, int Revision, int PlanRevision, string PlanSha256, int SpecificationVersion,
        string SpecificationSha256, string ArchitectureSha256, IReadOnlyList<string> Operations, string PolicySha256,
        string Status, DateTimeOffset CreatedUtc, DateTimeOffset? ApprovedUtc, bool Current, string EffectiveStatus)
    {
        public static PolicyView From(DelegationState state, DelegationPolicy p) =>
            new(p.ProjectId.Value, p.Revision, p.PlanRevision, p.PlanSha256, p.SpecificationVersion, p.SpecificationSha256,
                p.ArchitectureSha256, [.. p.Operations.Select(o => o.ToString())], p.PolicySha256, p.Status.ToString(),
                p.CreatedUtc, p.ApprovedUtc, state.IsCurrent(p), state.EffectiveStatus(p));
    }

    public static RouteGroupBuilder MapDelegationEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/engineering-delegation", async (string projectId, DelegationService delegation,
            CancellationToken cancellation) =>
        {
            var state = await delegation.ReadAsync(ProjectId.Parse(projectId), cancellation);
            return Results.Ok(new PolicyReadView(state.Latest is { } latest ? PolicyView.From(state, latest) : null));
        })
            .WithName("V9Delegation").Produces<PolicyReadView>();

        api.MapGet("/projects/{projectId}/upfront-team-authorization", async (string projectId,
            ITeamAuthorizationEvidenceReader reader, CancellationToken cancellation) =>
            Results.Ok(new AuthorizationReadView(await reader.ReadAsync(ProjectId.Parse(projectId), cancellation))))
            .WithName("V9TeamAuthorization").Produces<AuthorizationReadView>();

        api.MapGet("/projects/{projectId}/engineering-delegation/history", async (string projectId,
            DelegationService delegation, CancellationToken cancellation) =>
        {
            var state = await delegation.ReadAsync(ProjectId.Parse(projectId), cancellation);
            return Results.Ok(new PolicyHistoryView([.. state.History.Select(p => PolicyView.From(state, p))]));
        })
            .WithName("V9DelegationHistory").Produces<PolicyHistoryView>();

        api.MapPost("/projects/{projectId}/engineering-delegation/propose", (string projectId, ProposeDelegationRequest request,
            DelegationService delegation, CancellationToken cancellation) =>
            ViewAsync(delegation, ProjectId.Parse(projectId), id => delegation.ProposeAsync(id, request, cancellation), cancellation))
            .WithName("V9ProposeDelegation").Produces<PolicyView>();

        api.MapPost("/projects/{projectId}/engineering-delegation/approve", (string projectId, ReviewDelegationRequest request,
            DelegationService delegation, CancellationToken cancellation) =>
            ViewAsync(delegation, ProjectId.Parse(projectId), id => delegation.ApproveAsync(id, request, cancellation), cancellation))
            .WithName("V9ApproveDelegation").Produces<PolicyView>();

        api.MapPost("/projects/{projectId}/engineering-delegation/revoke", (string projectId, ReviewDelegationRequest request,
            DelegationService delegation, CancellationToken cancellation) =>
            ViewAsync(delegation, ProjectId.Parse(projectId), id => delegation.RevokeAsync(id, request, cancellation), cancellation))
            .WithName("V9RevokeDelegation").Produces<PolicyView>();

        return api;
    }

    private static async Task<IResult> ViewAsync(DelegationService delegation, ProjectId id,
        Func<ProjectId, Task<DelegationPolicy>> change, CancellationToken cancellation)
    {
        var policy = await change(id);
        var state = await delegation.ReadAsync(id, cancellation);
        return Results.Ok(PolicyView.From(state, state.History.Single(p => p.Revision == policy.Revision)));
    }
}
