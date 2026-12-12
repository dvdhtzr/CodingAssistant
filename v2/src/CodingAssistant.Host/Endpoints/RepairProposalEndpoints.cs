using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Review;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

public static class RepairProposalEndpoints
{
    public sealed record RepairProposalLatestView(RepairProposalView? Snapshot);

    public static RouteGroupBuilder MapRepairProposalEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/engineering-issues", async (string projectId, string? runId,
            RepairProposalService service, CancellationToken cancellation) =>
            Results.Ok(await service.IssuesAsync(ProjectId.Parse(projectId), runId, cancellation)))
            .WithName("V9EngineeringIssues").Produces<EngineeringIssuePage>();

        api.MapPost("/projects/{projectId}/engineering-issues/verify", async (string projectId, VerifyIssueRequest request,
            IssueVerificationService service, CancellationToken cancellation) =>
            Results.Ok(await service.StartAsync(ProjectId.Parse(projectId), request, cancellation)))
            .WithName("V9VerifyIssue").Produces<IssueVerificationView>();

        api.MapGet("/projects/{projectId}/engineering-issues/verifications/{id}", async (string projectId, string id,
            IssueVerificationService service, CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(ProjectId.Parse(projectId), id, cancellation)))
            .WithName("V9IssueVerification").Produces<IssueVerificationView>();

        api.MapPost("/projects/{projectId}/engineering-issues/{issueId}/disposition", async (string projectId, string issueId,
            RecordIssueDispositionRequest request, IssueDispositionService service, CancellationToken cancellation) =>
            Results.Ok(await service.DisposeAsync(ProjectId.Parse(projectId),
                new IssueDispositionCommand(issueId, request.Rationale, request.ExpectedRevision, request.OwnerAuthorized),
                cancellation)))
            .WithName("V9IssueDisposition").Produces<IssueDispositionRecord>();

        const string proposals = "/projects/{projectId}/repair-proposals";
        api.MapPost(proposals, async (string projectId, CreateRepairProposalRequest request,
            RepairProposalService service, CancellationToken cancellation) =>
            Results.Ok(await service.ProposeAsync(ProjectId.Parse(projectId), request, cancellation)))
            .WithName("V9ProposeRepair").Produces<RepairProposalView>();

        api.MapGet(proposals + "/latest", async (string projectId, RepairProposalService service, CancellationToken cancellation) =>
            Results.Ok(new RepairProposalLatestView(await service.LatestAsync(ProjectId.Parse(projectId), cancellation))))
            .WithName("V9LatestRepair").Produces<RepairProposalLatestView>();

        api.MapGet(proposals + "/{proposalId}/triage", async (string projectId, string proposalId,
            RepairProposalService service, CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(ProjectId.Parse(projectId), proposalId, cancellation)))
            .WithName("V9RepairProposal").Produces<RepairProposalView>();

        api.MapPost(proposals + "/{proposalId}/triage", async (string projectId, string proposalId,
            ClassifyRepairFindingRequest request, RepairProposalService service, CancellationToken cancellation) =>
            Results.Ok(await service.ClassifyAsync(ProjectId.Parse(projectId), proposalId, request, cancellation)))
            .WithName("V9ClassifyRepair").Produces<RepairProposalView>();

        return api;
    }
}
