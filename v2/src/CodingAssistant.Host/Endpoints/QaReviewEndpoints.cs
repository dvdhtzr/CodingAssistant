using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

public static class QaReviewEndpoints
{
    public static RouteGroupBuilder MapQaReviewEndpoints(this RouteGroupBuilder api)
    {
        const string reviews = "/projects/{projectId}/qa-reviews";
        api.MapPost(reviews, async (string projectId, StartLeadReviewRequest request, QaReviewService service,
            CancellationToken cancellation) =>
        {
            var review = await service.StartAsync(ProjectId.Parse(projectId), request, cancellation);
            return Results.Accepted($"/api/projects/{projectId}/qa-reviews/{review.Id}", review);
        });

        api.MapGet(reviews + "/latest", async (string projectId, QaReviewService service, CancellationToken cancellation) =>
            Results.Ok(new { snapshot = await service.LatestAsync(ProjectId.Parse(projectId), cancellation) }));

        api.MapGet(reviews + "/{reviewId}", async (string projectId, string reviewId, QaReviewService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(ProjectId.Parse(projectId), reviewId, cancellation)));

        api.MapPost(reviews + "/{reviewId}/cancel", async (string projectId, string reviewId, QaReviewService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.CancelAsync(ProjectId.Parse(projectId), reviewId, cancellation)));

        return api;
    }
}
