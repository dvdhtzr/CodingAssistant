using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Reviews;

namespace CodingAssistant.Application.Reviews;

/// <summary>One claim the owner wants placed, as the request states it.</summary>
public sealed record StartProjectReviewClaim(string? Id, string? Text);

/// <summary>What the owner wants reviewed in the exact snapshot they were looking at.</summary>
public sealed record StartProjectReviewRequest(string? SourceRevision, string? Request,
    IReadOnlyList<StartProjectReviewClaim>? Claims);

/// <summary>Payload of the durable job.</summary>
public sealed record ProjectReviewJob(string ProjectId, string ReviewId);

/// <summary>What the model sees. The request is the owner's; every file is untrusted imported data.</summary>
public sealed record ProjectReviewCall(ProjectId ProjectId, string Model, string? ModelDigest, string ReferenceId,
    string SourceRevision, string Request, IReadOnlyList<ReviewClaim> Claims,
    IReadOnlyDictionary<string, GuideFile> Files);

public sealed record ReportedReview(string Summary, IReadOnlyList<ReviewFinding> Findings,
    IReadOnlyList<ReviewClaimVerdict> Verdicts);

/// <summary>
/// Reviews a saved snapshot with a local model (implemented in the Agents project). It has no tools,
/// writes no file and changes nothing: its whole answer is where things are.
/// </summary>
public interface IProjectReviewer
{
    /// <summary>The files the model wants to read, all of them from the candidates.</summary>
    Task<IReadOnlyList<GuideFile>> ChooseAsync(ProjectReviewCall call, IReadOnlyList<GuideFile> candidates,
        CancellationToken cancellation);

    /// <summary>A review whose every place is in the snapshot.</summary>
    Task<ReportedReview> ReviewAsync(ProjectReviewCall call, IReadOnlyList<GuideExcerpt> excerpts,
        CancellationToken cancellation);
}

/// <summary>Owner of <c>project_reviews</c>.</summary>
public interface IProjectReviewStore
{
    Task<IReadOnlyList<ProjectReview>> ListAsync(ProjectId projectId, string importId, int limit,
        CancellationToken cancellation);

    Task<ProjectReview?> FindAsync(ProjectId projectId, string reviewId, CancellationToken cancellation);

    /// <summary>False if the project already has a running one.</summary>
    Task<bool> TryAddAsync(ProjectReview review, CancellationToken cancellation);

    /// <summary>One update in its own transaction. A concurrent one is INVALID_STATE.</summary>
    Task<ProjectReview> UpdateAsync(ProjectId projectId, string reviewId, Action<ProjectReview> update,
        CancellationToken cancellation);

    /// <summary>Ends everything a previous process left unfinished. Called once at startup.</summary>
    Task InterruptRunningAsync(DateTimeOffset now, CancellationToken cancellation);
}
