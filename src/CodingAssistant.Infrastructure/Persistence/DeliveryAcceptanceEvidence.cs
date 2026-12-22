using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Read-only planning history. No stored proposal or caller assertion can stand in for actual runtime evidence.</summary>
internal static class DeliveryAcceptanceEvidence
{
    internal static async Task<DeliveryAcceptancePreparation> ReadAsync(AppDbContext db, INativePlanReceipts receipts, ProjectId project,
        VerificationSource? source, bool current, BehavioralCoverageReadback? coverage, CancellationToken cancellation)
    {
        DeliveryNativePlan? plan = null;
        if (source is not null)
        {
            var run = source.State.Run;
            var review = await db.NativeEvaluationReviews.Where(r => r.ProjectId == project && r.RunId == run.Id)
                .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellation);
            if (review is not null)
            {
                var identity = review.Identity;
                try
                {
                    identity.RequireValid();
                    await receipts.RequireAsync(db, review, identity, cancellation);
                    var proposal = await db.NativeExecutionProposals.SingleOrDefaultAsync(p => p.ReviewId == review.Id, cancellation);
                    var matches = current && coverage is { MatchesCurrentSavedEvidence: true } &&
                        identity.BehavioralReviewId == coverage.Authority.AdvisoryReviewId &&
                        identity.CoverageAuthoritySha256 == coverage.Authority.AuthoritySha256 &&
                        identity.ContractSha256 == coverage.Authority.ContractSha256 &&
                        identity.EvaluatorSha256 == coverage.Authority.EvaluatorSha256 &&
                        identity.ProjectId == project.Value && identity.RunId == run.Id &&
                        identity.SourceFingerprint == source.State.SourceFingerprint() &&
                        identity.LineageSha256 == source.LineageSha256 &&
                        identity.PlanSha256 == run.PlanSha256 && identity.SpecificationSha256 == run.SpecificationSha256 &&
                        identity.ArchitectureSha256 == run.ArchitectureSha256 && identity.Model == run.Model &&
                        review.Matches(identity, review.RequestId) &&
                        (proposal is null || proposal.Matches(review, identity, proposal.RequestId));
                    plan = new(review.Id, review.State.ToString(), identity.ReviewSha256,
                        proposal?.Id, proposal?.State.ToString(), matches);
                }
                catch (DomainException)
                {
                    // Corrupt historical evidence is not a current native plan.
                }
            }
        }

        var cleanupPending = await db.NativeDispatchObligations.AnyAsync(cancellation);
        return new(plan, cleanupPending,
            ["FRESH_PINNED_NATIVE_PLAN_REVALIDATION", "OWNER_EXECUTION_PROMOTION_AND_EXACT_ADMISSION",
                "QUALIFIED_INDEPENDENT_RUNTIME_RESULTS", "EXACT_ATTEMPT_CLEANUP_CONFIRMED",
                "PRODUCT_OWNER_ACCEPTANCE_OF_EXACT_VERIFIED_ARTIFACT"]);
    }
}
