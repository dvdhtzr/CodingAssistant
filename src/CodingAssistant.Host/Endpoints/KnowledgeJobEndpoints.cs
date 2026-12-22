using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.KnowledgeWorkflows;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Additional owner-confirmed context for the existing source-only job types.</summary>
internal static class KnowledgeJobEndpoints
{
    internal static void MapKnowledgeJobEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/engineering/preview", async (string projectId, KnowledgeEngineeringRequest request,
            KnowledgeJobService service, CancellationToken cancellation) =>
            Results.Ok(await service.PreviewEngineeringAsync(ProjectId.Parse(projectId), request, cancellation)))
            .WithName("V9KnowledgeEngineeringPreview").Produces<KnowledgeJobPreview>();

        group.MapPost("/engineering/start", async (string projectId, KnowledgeEngineeringRequest request,
            KnowledgeJobService service, CancellationToken cancellation) =>
        {
            var state = await service.StartEngineeringAsync(ProjectId.Parse(projectId), request, cancellation);
            return Results.Accepted($"/api/projects/{projectId}/engineering-runs/{state.Run.Id}", EngineeringEndpoints.RunView.From(state));
        })
            .WithName("V9KnowledgeEngineeringStart").Produces<EngineeringEndpoints.RunView>(StatusCodes.Status202Accepted);

        group.MapPost("/lead-review/preview", async (string projectId, KnowledgeReviewRequest request,
            KnowledgeJobService service, CancellationToken cancellation) =>
            Results.Ok(await service.PreviewReviewAsync(ProjectId.Parse(projectId), AgentRole.LeadSoftwareEngineer, request, cancellation)))
            .WithName("V9KnowledgeLeadPreview").Produces<KnowledgeJobPreview>();

        group.MapPost("/lead-review/start", async (string projectId, KnowledgeReviewRequest request,
            KnowledgeJobService service, CancellationToken cancellation) =>
            Results.Accepted(value: await service.StartLeadAsync(ProjectId.Parse(projectId), request, cancellation)))
            .WithName("V9KnowledgeLeadStart").Produces<LeadReviewView>(StatusCodes.Status202Accepted);

        group.MapPost("/qa-review/preview", async (string projectId, KnowledgeReviewRequest request,
            KnowledgeJobService service, CancellationToken cancellation) =>
            Results.Ok(await service.PreviewReviewAsync(ProjectId.Parse(projectId), AgentRole.QaEngineer, request, cancellation)))
            .WithName("V9KnowledgeQaPreview").Produces<KnowledgeJobPreview>();

        group.MapPost("/qa-review/start", async (string projectId, KnowledgeReviewRequest request,
            KnowledgeJobService service, CancellationToken cancellation) =>
            Results.Accepted(value: await service.StartQaAsync(ProjectId.Parse(projectId), request, cancellation)))
            .WithName("V9KnowledgeQaStart").Produces<QaReviewView>(StatusCodes.Status202Accepted);
    }
}
