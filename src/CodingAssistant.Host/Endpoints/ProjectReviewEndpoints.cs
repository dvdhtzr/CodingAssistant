using CodingAssistant.Application.Reviews;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Reviews;

namespace CodingAssistant.Host.Endpoints;

/// <summary>
/// Reviews of a saved snapshot: the owner asks what is wrong with it, or whether claims about it hold,
/// and reads back where the review says things are. Nothing here changes or runs the snapshot.
/// </summary>
public static class ProjectReviewEndpoints
{
    /// <summary>Where the review says something is. The place is in the snapshot; whether it is right is not said here.</summary>
    public sealed record V9ReviewFinding(string Path, string Symbol);

    /// <summary>One claim placed, and the file the review says settles it.</summary>
    public sealed record V9ReviewVerdict(string ClaimId, string Verdict, string? Path);

    /// <summary><c>Findings</c> and <c>Verdicts</c> are there once every place is in the snapshot. Nobody has said they are right.</summary>
    public sealed record V9ProjectReview(string Id, string SourceRevision, string Request, string Status, string? ErrorCode,
        string Model, string? Summary, IReadOnlyList<V9ReviewFinding> Findings, IReadOnlyList<V9ReviewVerdict> Verdicts,
        string CreatedUtc);

    public sealed record V9ProjectReviewPage(string ImportId, IReadOnlyList<V9ProjectReview> Reviews);

    public static RouteGroupBuilder MapProjectReviewEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        const string reviews = "/projects/{projectId}/atlas-imports/{importId}/reviews";

        api.MapGet(reviews, async (string projectId, string importId, ProjectReviewService service,
            CancellationToken cancellation) =>
            Results.Ok(View(importId, await service.ListAsync(ProjectId.Parse(projectId), importId, cancellation))))
            .WithName("V9ProjectReviews").Produces<V9ProjectReviewPage>();

        api.MapPost(reviews, async (string projectId, string importId, StartProjectReviewRequest request,
            ProjectReviewService service, CancellationToken cancellation) =>
            Results.Ok(View(importId, await service.StartAsync(ProjectId.Parse(projectId), importId, request, cancellation))))
            .WithName("V9StartProjectReview").Produces<V9ProjectReviewPage>();

        api.MapPost(reviews + "/{reviewId}/cancel", async (string projectId, string importId, string reviewId,
            ProjectReviewService service, CancellationToken cancellation) =>
            Results.Ok(View(importId, await service.CancelAsync(ProjectId.Parse(projectId), importId, reviewId, cancellation))))
            .WithName("V9CancelProjectReview").Produces<V9ProjectReviewPage>();

        return api;
    }

    private static V9ProjectReviewPage View(string importId, IReadOnlyList<ProjectReview> reviews) =>
        new(importId, [.. reviews.Select(review => new V9ProjectReview(review.Id, review.SourceRevision, review.Request,
            review.Status.ToString(), review.ErrorCode, review.Model, review.Summary,
            [.. review.Findings.Select(finding => new V9ReviewFinding(finding.Path, finding.Symbol))],
            [.. review.Verdicts.Select(verdict => new V9ReviewVerdict(verdict.ClaimId, verdict.Verdict.ToString(), verdict.Path))],
            review.CreatedUtc.UtcDateTime.ToString("O")))]);
}
