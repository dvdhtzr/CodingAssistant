using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Shared ordinary/coordinated planning conflict fence. All checks are in the
/// lease or artifact write transaction, so a concurrent reservation cannot slip between
/// the check and persistence. Explicit owner answers/approvals remain possible while waiting.</summary>
internal static class EfCoordinationConflictFence
{
    public static async Task RequireOrdinaryWriteAsync(AppDbContext context, ProjectId project,
        bool preparingProposal, CancellationToken cancellation)
    {
        if (await context.CoordinationGrants.AnyAsync(g => g.ProjectId == project &&
            g.Phase == CoordinationPhase.SourceAndReview && g.State == CoordinationGrantState.Approved, cancellation))
        {
            // Source preparation is bound to the exact approved planning artifacts.
            // Stop the grant explicitly before changing them.
            throw new DomainException(ErrorCode.Busy);
        }

        var grant = await ActiveAsync(context, project, cancellation);
        if (grant is null)
        {
            return;
        }

        if (preparingProposal || await PendingAsync(context, grant, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }
    }

    public static async Task RequireLeaseAsync(AppDbContext context, InferenceLease lease,
        CancellationToken cancellation)
    {
        const string prefix = "coordination:";
        if (lease.ReferenceId.StartsWith(prefix, StringComparison.Ordinal))
        {
            var id = JobId.Parse(lease.ReferenceId[prefix.Length..]);
            var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == id, cancellation)
                ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
            var request = new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt,
                job.PayloadJson, job.BindingSha256);
            var work = await EfCoordinationPlanningFence.RequireAsync(context, request, true,
                lease.StartedUtc, cancellation);
            if (lease.ProjectId != work.Grant.ProjectId || lease.Role != CoordinationOperations.Role(work.Input.Operation) ||
                lease.Model != work.Input.Model || lease.SourceSha256 != work.Input.Digest())
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            return;
        }

        var grant = await ActiveAsync(context, lease.ProjectId, cancellation);
        if (grant is null)
        {
            return;
        }

        // No ordinary proposal dispatch under active coordination, including optional
        // knowledge/skill variants. Explicit interview turns are allowed only when idle.
        if (lease.Role is AgentRole.ProductOwner or AgentRole.SolutionArchitect or AgentRole.TechnicalLead &&
            !(lease.Role == AgentRole.ProductOwner && lease.ReferenceId.StartsWith("interview:", StringComparison.Ordinal)) ||
            await PendingAsync(context, grant, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }
    }

    private static Task<CoordinationGrant?> ActiveAsync(AppDbContext context, ProjectId project,
        CancellationToken cancellation) => context.CoordinationGrants.SingleOrDefaultAsync(g =>
        g.ProjectId == project && g.Phase == CoordinationPhase.Planning &&
        g.State == CoordinationGrantState.Approved, cancellation);

    private static async Task<bool> PendingAsync(AppDbContext context, CoordinationGrant grant,
        CancellationToken cancellation)
    {
        var history = await context.CoordinationIntents.Where(i => i.ProjectId == grant.ProjectId &&
            i.GrantId == grant.Id).ToListAsync(cancellation);
        foreach (var intent in history)
        {
            if (intent.State != CoordinationIntentState.Succeeded)
            {
                return true;
            }

            var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(intent.JobId), cancellation);
            if (job is not { State: JobState.Succeeded })
            {
                return true;
            }
        }

        return false;
    }
}
