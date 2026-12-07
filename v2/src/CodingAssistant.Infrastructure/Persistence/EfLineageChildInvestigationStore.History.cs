using CodingAssistant.Domain;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfLineageChildInvestigationStore
{
    internal static async Task<string> HistoricalInvestigationHashAsync(AppDbContext db,
        LineageRepairAuthorization authority, LineageCoordinationHandoff handoff,
        LineageConvergenceDecision convergence, string assignmentSourceSha256, CancellationToken cancellation)
    {
        var pair = await CapturePairAsync(db, authority.ProjectId, handoff, cancellation, pinnedParent: true, historical: true)
            ?? throw new DomainException(ErrorCode.SourceChanged);
        var reviews = await EfLineageChildReviewStore.ViewsAsync(db, authority.ProjectId, handoff.ChildSessionId, cancellation);
        var proposals = await ProposalsAsync(db, pair, create: false, DateTimeOffset.UnixEpoch, cancellation);
        var plans = proposals.Select(p => AdaptiveRemediationPlan.Reconstruct(pair.Session, handoff.Child, pair.Source, p, 1)).ToArray();
        foreach (var proposal in proposals)
        {
            var decisions = proposal.Decisions();
            if (decisions.Count != proposal.Snapshot().Findings.Count)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            foreach (var decision in decisions)
            {
                if (decision.Delegated is not { } receipt || receipt.Binding.SessionId != handoff.ChildSessionId ||
                    receipt.Binding.SessionRevision != 1 || !await db.Jobs.AnyAsync(j => j.ProjectId == authority.ProjectId &&
                        j.Id == JobId.Parse(receipt.JobId) && j.State == JobState.Succeeded, cancellation))
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }
            }
        }

        return CanonicalJson.Hash(new
        {
            reviews,
            plans = plans.Select(p => p.Digest()).ToArray(),
            concerns = convergence.OpenConcerns,
            SourceSha256 = assignmentSourceSha256,
        }).Value;
    }
}
