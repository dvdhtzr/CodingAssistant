using CodingAssistant.Application.Collaboration;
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
        LineageConvergenceDecision convergence, string assignmentSourceSha256, LineageContinuationIntent intent, CancellationToken cancellation)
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

        var actions = plans.SelectMany(p => p.Actions).ToArray();
        if (actions.Any(a => a.Kind is "InvestigateEvidence" or "ClarifySpecification" or "ProposePlanChange"))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var candidatePaths = plans.SelectMany(p => p.RepairCandidatePaths).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToArray();
        var selection = await LineageWorkSelectionEvidence.SelectAsync(db, authority, convergence, pair.Source, plans,
            candidatePaths, cancellation);
        if (selection is null || selection.ProposalId != intent.ProposalId || selection.WorkItemId != intent.WorkItemId ||
            !selection.Paths.SequenceEqual(intent.Paths, StringComparer.Ordinal) ||
            !selection.AdditionalConcerns.SequenceEqual(intent.AdditionalConcerns ?? []))
        {
            throw new DomainException(ErrorCode.SourceChanged);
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
