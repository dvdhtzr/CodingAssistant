using CodingAssistant.Domain;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Reconstructs the same serial work selection from current or historically pinned proposal receipts.</summary>
internal static class LineageWorkSelectionEvidence
{
    internal static async Task<LineageWorkSelection?> SelectAsync(AppDbContext db, LineageRepairAuthorization authority,
        LineageConvergenceDecision convergence, EngineeringRunState source, IReadOnlyList<AdaptiveRemediationPlan> plans,
        IReadOnlyList<string> candidatePaths, CancellationToken cancellation)
    {
        var fresh = new List<LineageWorkConcern>();
        foreach (var plan in plans)
        {
            var proposal = await EfRepairProposalStore.FindAsync(db, authority.ProjectId, plan.ProposalId, cancellation);
            if (proposal.SnapshotSha256 != plan.ProposalSha256 || proposal.TriageSha256 != plan.TriageSha256 ||
                proposal.Revision != plan.TriageRevision)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            foreach (var finding in EfRepairRecoveryStore.ClassifiedBlocking(proposal))
            {
                var path = finding.Value.Path;
                if (!plan.RepairCandidatePaths.Contains(path, StringComparer.Ordinal))
                {
                    return null;
                }

                var file = source.Sources.SingleOrDefault(f => f.Path == path)
                    ?? throw new DomainException(ErrorCode.SourceChanged);
                if (!source.Tasks.Any(t => t.WorkItemId == file.LastWorkItemId && t.Status == EngineeringTaskStatus.Completed))
                {
                    return null;
                }

                fresh.Add(new(new LineageConcern(finding.Key, path), proposal.Id, file.LastWorkItemId));
            }
        }

        return LineageWorkSelection.Select(authority.Approval().Scope, convergence.OpenConcerns, fresh, candidatePaths);
    }
}
