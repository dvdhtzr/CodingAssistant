using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

public static class LeadReviewEndpoints
{
    public sealed record LeadSnapshotView(LeadReviewView? Snapshot);

    public static RouteGroupBuilder MapLeadReviewEndpoints(this RouteGroupBuilder api)
    {
        const string reviews = "/projects/{projectId}/lead-reviews";
        api.MapPost(reviews, async (string projectId, StartLeadReviewRequest request, LeadReviewService service,
            CancellationToken cancellation) =>
        {
            var review = await service.StartAsync(ProjectId.Parse(projectId), request, cancellation);
            return Results.Accepted($"/api/projects/{projectId}/lead-reviews/{review.Id}", review);
        })
            .WithName("V9StartLeadReview").Produces<LeadReviewView>(StatusCodes.Status202Accepted);

        api.MapGet(reviews + "/latest", async (string projectId, LeadReviewService service, CancellationToken cancellation) =>
            Results.Ok(new LeadSnapshotView(await service.LatestAsync(ProjectId.Parse(projectId), cancellation))))
            .WithName("V9LatestLeadReview").Produces<LeadSnapshotView>();

        api.MapGet(reviews + "/{reviewId}", async (string projectId, string reviewId, LeadReviewService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(ProjectId.Parse(projectId), reviewId, cancellation)))
            .WithName("V9LeadReview").Produces<LeadReviewView>();

        api.MapPost(reviews + "/{reviewId}/cancel", async (string projectId, string reviewId, LeadReviewService service,
            CancellationToken cancellation) =>
            Results.Ok(await service.CancelAsync(ProjectId.Parse(projectId), reviewId, cancellation)))
            .WithName("V9CancelLeadReview").Produces<LeadReviewView>();

        return api;
    }
}
