using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

/// <summary>
/// Starts the lead review of the repaired child run, then its proposal once that review is reviewed. Each call only
/// advances the chain one step, so repeated recovery never starts a second review or a second proposal. Classification
/// and admission stay with the owner. A failed or cancelled child review is refused, so the owner must intervene.
/// </summary>
public sealed class AlternateRepairPreparer(ILeadReviewStore reviews, Lazy<LeadReviewService> leadReviews,
    RepairProposalService proposals) : IAlternateRepairPreparer
{
    public async Task<AlternateRepairPreparation> PrepareAsync(ProjectId project, string childRunId, string childSourceSha256,
        CancellationToken cancellation)
    {
        var review = await reviews.LatestAsync(project, cancellation);
        if (review is null || review.RunId != childRunId || review.SourceSha256 != childSourceSha256)
        {
            var started = await leadReviews.Value.StartAsync(project, new StartLeadReviewRequest(childRunId, childSourceSha256),
                cancellation);
            return new AlternateRepairPreparation(AlternateRepairStage.ReviewStarted, started.Id);
        }

        if (review.State == nameof(LeadReviewState.Running))
        {
            return new AlternateRepairPreparation(AlternateRepairStage.AwaitingReview, review.Id);
        }

        if (review.State != nameof(LeadReviewState.Reviewed))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var latest = await proposals.LatestAsync(project, cancellation);
        if (latest is not null && latest.Snapshot.ReviewId == review.Id && latest.Snapshot.RunId == childRunId)
        {
            return new AlternateRepairPreparation(AlternateRepairStage.ProposalReady, review.Id, latest.Id);
        }

        var proposal = await proposals.ProposeAsync(project, new CreateRepairProposalRequest(null, review.Id), cancellation);
        return new AlternateRepairPreparation(AlternateRepairStage.ProposalReady, review.Id, proposal.Id);
    }
}
