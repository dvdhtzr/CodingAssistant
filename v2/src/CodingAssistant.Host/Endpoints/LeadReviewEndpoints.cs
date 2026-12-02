using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

public static class LeadReviewEndpoints
{
    public static RouteGroupBuilder MapLeadReviewEndpoints(this RouteGroupBuilder api)
    {
        const string reviews = "/projects/{projectId}/lead-reviews";
        api.MapPost(reviews, async (string projectId, StartLeadReviewRequest request, LeadReviewService service,
            CancellationToken cancellation) =>
        {
            var review = await service.StartAsync(ProjectId.Parse(projectId), request, cancellation);
            return Results.Accepted($"/api/projects/{projectId}/lead-reviews/{review.Id}", review);
        });

        api.MapGet(reviews + "/latest", async (string projectId, LeadReviewService service, CancellationToken cancellation) =>
            Results.Ok(new { snapshot = await service.LatestAsync(ProjectId.Parse(projectId), cancellation) }));

        api.MapGet(reviews + "/{reviewId}", async (string projectId, string reviewId, LeadReviewService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(ProjectId.Parse(projectId), reviewId, cancellation)));

        api.MapPost(reviews + "/{reviewId}/cancel", async (string projectId, string reviewId, LeadReviewService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.CancelAsync(ProjectId.Parse(projectId), reviewId, cancellation)));

        return api;
    }
}
