using CodingAssistant.Application.Projects;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of the <c>projects</c> table.</summary>
internal sealed class EfProjectStore(IDbContextFactory<AppDbContext> contexts) : IProjectStore
{
    private const int SqliteConstraint = 19;

    public async Task<Project?> FindAsync(ProjectId id, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await FindAsync(context, id, cancellation);
    }

    internal static Task<Project?> FindAsync(AppDbContext context, ProjectId id, CancellationToken cancellation) =>
        context.Projects.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, cancellation);

    public async Task<Project?> FindByRequestAsync(string requestId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.Projects.AsNoTracking().SingleOrDefaultAsync(p => p.RequestId == requestId, cancellation);
    }

    public async Task<bool> TryAddAsync(Project project, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.Projects.Add(project);
        try
        {
            await context.SaveChangesAsync(cancellation);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: SqliteConstraint })
        {
            return false; // A concurrent create with the same request ID won.
        }
    }

    public async Task<IReadOnlyList<Project>> ListAsync(int limit, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.Projects.AsNoTracking()
            .OrderByDescending(p => p.CreatedUtc).ThenByDescending(p => p.Id)
            .Take(limit)
            .ToListAsync(cancellation);
    }

    public async Task<bool> DeleteAsync(ProjectId id, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.Projects.Where(p => p.Id == id).ExecuteDeleteAsync(cancellation) == 1;
    }

    public async Task<bool> ResetAsync(ProjectId id, WorkflowResetScope scope, string requestId, DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        if (!await context.Projects.AnyAsync(p => p.Id == id, cancellation)) return false;
        if (await context.ActivityEvents.AnyAsync(e => e.ProjectId == id && e.Kind == "WorkflowReset" &&
            e.ReferenceType == "WorkflowReset" && e.ReferenceId == requestId, cancellation)) return true;

        if (scope is WorkflowResetScope.Quality or WorkflowResetScope.Engineering or WorkflowResetScope.Plan or
            WorkflowResetScope.Architecture or WorkflowResetScope.Discovery or WorkflowResetScope.All)
        {
            if ((int)scope >= (int)WorkflowResetScope.Quality)
            {
                await context.RepairRechecks.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.RepairProposals.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.IssueDispositions.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.LeadReviews.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
            }
            if ((int)scope >= (int)WorkflowResetScope.Engineering)
            {
                await context.EngineeringSourceInheritance.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.EngineeringSourceProvenance.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.EngineeringSourceWrites.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.SourceSmokeReceipts.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.EngineeringMessages.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.AgentCommunications.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.EngineeringRuns.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.DelegationPolicies.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.WorkPlanRevisions.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
            }
            if ((int)scope >= (int)WorkflowResetScope.Plan)
            {
                await context.CoordinationIntents.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.CoordinationGrants.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.CollaborationSessions.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.DelegatedRepairAuthorizations.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.LineageRepairAuthorizations.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.ImplementationPlans.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
            }
            if ((int)scope >= (int)WorkflowResetScope.Architecture)
                await context.ArchitectureDecisions.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
            if ((int)scope >= (int)WorkflowResetScope.Discovery)
            {
                await context.Specifications.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.InterviewMessages.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.InterviewSessions.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.AgentRoleModels.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.InferenceLeases.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.ProjectDrafts.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.HtmlArtifacts.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.TaskBuilds.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.KnowledgeSources.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
                await context.McpCapabilityGrants.Where(x => x.ProjectId == id).ExecuteDeleteAsync(cancellation);
            }
        }

        context.ActivityEvents.Add(ActivityEvent.Create(id, "WorkflowReset", now,
            new ActivityDetails(ReferenceType: "WorkflowReset", ReferenceId: requestId,
                PayloadJson: "{\"scope\":\"" + scope.ToString().ToLowerInvariant() + "\",\"projectId\":\"" + id.Value + "\"}")));
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return true;
    }
}
