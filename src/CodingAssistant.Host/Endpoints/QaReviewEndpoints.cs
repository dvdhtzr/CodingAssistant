using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

public static class QaReviewEndpoints
{
    public sealed record QaSnapshotView(QaReviewView? Snapshot);

    public static RouteGroupBuilder MapQaReviewEndpoints(this RouteGroupBuilder api)
    {
        const string reviews = "/projects/{projectId}/qa-reviews";
        api.MapPost(reviews, async (string projectId, StartLeadReviewRequest request, QaReviewService service,
            CancellationToken cancellation) =>
        {
            var review = await service.StartAsync(ProjectId.Parse(projectId), request, cancellation);
            return Results.Accepted($"/api/projects/{projectId}/qa-reviews/{review.Id}", review);
        })
            .WithName("V9StartQaReview").Produces<QaReviewView>(StatusCodes.Status202Accepted);

        api.MapGet(reviews + "/latest", async (string projectId, QaReviewService service, CancellationToken cancellation) =>
            Results.Ok(new QaSnapshotView(await service.LatestAsync(ProjectId.Parse(projectId), cancellation))))
            .WithName("V9LatestQaReview").Produces<QaSnapshotView>();

        api.MapGet(reviews + "/{reviewId}", async (string projectId, string reviewId, QaReviewService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(ProjectId.Parse(projectId), reviewId, cancellation)))
            .WithName("V9QaReview").Produces<QaReviewView>();

        api.MapPost(reviews + "/{reviewId}/cancel", async (string projectId, string reviewId, QaReviewService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.CancelAsync(ProjectId.Parse(projectId), reviewId, cancellation)))
            .WithName("V9CancelQaReview").Produces<QaReviewView>();

        return api;
    }
}
