using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EfAdaptiveWorkPlanEvidenceReader(IDbContextFactory<AppDbContext> contexts) : IAdaptiveWorkPlanEvidenceReader
{
    public async Task<AdaptiveWorkPlanEvidence> ReadAsync(ProjectId project, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        _ = await EfProjectStore.FindAsync(db, project, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        var delegation = await EfDelegationStore.LoadAsync(db, project, cancellation);
        var plan = delegation.CurrentPlan;
        WorkPlanGraph? graph = null;
        if (plan is not null)
        {
            var revision = await db.WorkPlanRevisions.Where(r => r.ProjectId == project && r.PlanSha256 == plan.PlanSha256)
                .OrderByDescending(r => r.Revision).FirstOrDefaultAsync(cancellation);
            graph = revision is null ? WorkPlanGraph.Initial(plan.Outline) : WorkPlanGraph.Restore(revision.Revision,
                JsonSerializer.Deserialize<WorkPlanPackage[]>(revision.PackagesJson) ?? throw new DomainException(ErrorCode.InvalidState));
        }

        var run = await db.EngineeringRuns.Where(r => r.ProjectId == project)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellation);
        var source = run is null ? null : await EfEngineeringVerificationReader.ReadAsync(db, project, run, cancellation);
        var session = await db.CollaborationSessions.Where(s => s.ProjectId == project && s.State == CollaborationSessionState.AwaitingDecision)
            .SingleOrDefaultAsync(cancellation);
        var view = session is null ? null : await EfCollaborationStore.ReadViewAsync(db, session, cancellation);
        var references = new List<AdaptivePlanReference>();
        if (session is not null && view is { Current: true } && source is not null && run == session.RunId)
        {
            var proposals = await db.RepairProposals.Where(p => p.ProjectId == project && p.RunId == run)
                .OrderBy(p => p.CreatedUtc).ThenBy(p => p.Id).Take(201).ToListAsync(cancellation);
            if (proposals.Count > 200)
            {
                throw new DomainException(ErrorCode.ProjectSizeLimit);
            }

            foreach (var proposal in proposals)
            {
                try
                {
                    await EfRepairProposalStore.RequireCurrentProposalAsync(db, proposal, cancellation);
                    var remediation = AdaptiveRemediationPlan.Build(session, view.Binding, source.State, proposal);
                    references.Add(new(proposal.Id, new AdaptiveRemediationView(remediation, remediation.Digest()), null));
                }
                catch (DomainException error)
                {
                    references.Add(new(proposal.Id, null, error.Error.Code));
                }
            }
        }

        var result = new AdaptiveWorkPlanEvidence(project.Value, plan?.PlanSha256, run, source?.State.SourceFingerprint(),
            graph, view, references);
        await transaction.CommitAsync(cancellation);
        return result;
    }
}
