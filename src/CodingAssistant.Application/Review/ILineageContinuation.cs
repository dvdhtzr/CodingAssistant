using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Review;

/// <summary>
/// The next automatic step of an approved repair lineage. Review jobs call it after they succeed; the collaboration
/// module decides whether anything follows. Every step is a separate saved job.
/// </summary>
public interface ILineageContinuation
{
    /// <summary>Starts the independent reviews when the recheck leaves approved work to continue.</summary>
    Task AfterRecheckAsync(ProjectId project, JobId recheck, string? bindingSha256, CancellationToken cancellation);

    Task AfterLeadReviewAsync(ProjectId project, JobId review, CancellationToken cancellation);

    Task AfterQaReviewAsync(ProjectId project, JobId review, CancellationToken cancellation);
}
