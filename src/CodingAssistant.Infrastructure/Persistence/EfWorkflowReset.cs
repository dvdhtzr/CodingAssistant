using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.CoordinationWorkflows;
using CodingAssistant.Application.Drafts;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Projects;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Deletes the saved records of one workflow stage and every later stage, in the caller's transaction.
/// A stage's jobs go with its records: job payloads name deleted runs and proposals, so a job left behind
/// breaks the views that list it. Activity history always remains.
/// </summary>
internal static class EfWorkflowReset
{
    private const string EventKind = "WorkflowReset";

    private static readonly string[] QualityJobs =
    [
        LeadReviewService.JobKind, QaReviewService.JobKind, RepairRecheckHandler.JobKind, IssueVerificationHandler.JobKind,
        CollaborationDecisionService.JobKind, DelegatedTriageService.JobKind, CoordinationRepairJob.JobKind,
    ];

    private static readonly string[] EngineeringJobs =
    [
        EngineeringService.JobKind, RepairCycleHandler.JobKind,
        BehavioralReviewHandler.JobKind, BehavioralAdvisoryHandler.JobKind,
    ];

    /// <returns>False when the project does not exist. An exact replay of a completed request deletes nothing.</returns>
    public static async Task<bool> ApplyAsync(AppDbContext context, ProjectId project, WorkflowResetScope scope,
        string requestId, DateTimeOffset now, CancellationToken cancellation)
    {
        if (!await context.Projects.AnyAsync(p => p.Id == project, cancellation))
        {
            return false;
        }

        var payload = JsonSerializer.Serialize(new { scope = scope.ToString().ToLowerInvariant(), projectId = project.Value });
        var earlier = await context.ActivityEvents.AsNoTracking().FirstOrDefaultAsync(e => e.ProjectId == project &&
            e.Kind == EventKind && e.ReferenceType == EventKind && e.ReferenceId == requestId, cancellation);
        if (earlier is not null)
        {
            return earlier.PayloadJson == payload ? true : throw new DomainException(ErrorCode.IdempotencyConflict);
        }

        await RequireIdleAsync(context, project, cancellation);
        await DeleteQualityAsync(context, project, cancellation);
        if (scope >= WorkflowResetScope.Engineering)
        {
            await DeleteEngineeringAsync(context, project, cancellation);
        }
        else
        {
            await StopSourceCoordinationAsync(context, project, now, cancellation);
        }

        if (scope >= WorkflowResetScope.Plan)
        {
            await context.CoordinationGrants.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
            await context.ImplementationPlans.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        }

        if (scope >= WorkflowResetScope.Architecture)
        {
            await context.ArchitectureDecisions.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        }

        if (scope >= WorkflowResetScope.Discovery)
        {
            await DeleteDiscoveryAsync(context, project, cancellation);
        }

        await DeleteJobsAsync(context, project, scope, cancellation);
        ActivityLog.Append(context, ActivityEvent.Create(project, EventKind, now,
            new ActivityDetails(ReferenceType: EventKind, ReferenceId: requestId, PayloadJson: payload)));
        await context.SaveChangesAsync(cancellation);
        return true;
    }

    // Checked in the deleting transaction, so no job or model call can start between the check and the delete.
    private static async Task RequireIdleAsync(AppDbContext context, ProjectId project, CancellationToken cancellation)
    {
        if (await JobTable.HasUnfinishedAsync(context, project, cancellation) ||
            await context.InferenceLeases.AnyAsync(l => l.ProjectId == project && l.State == InferenceLeaseState.Active, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }
    }

    private static async Task DeleteQualityAsync(AppDbContext context, ProjectId project, CancellationToken cancellation)
    {
        // Sessions carry the owner's repair grants. Authority to repair must not outlive the reviews behind it.
        await context.CollaborationSessions.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.RepairRechecks.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.RepairProposals.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.IssueDispositions.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.LeadReviews.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
    }

    private static async Task DeleteEngineeringAsync(AppDbContext context, ProjectId project, CancellationToken cancellation)
    {
        // Source coordination is bound to the exact run being deleted. Its intents are deleted with it.
        await context.CoordinationGrants.Where(x => x.ProjectId == project && x.Phase == CoordinationPhase.SourceAndReview)
            .ExecuteDeleteAsync(cancellation);
        await context.WebTestLists.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.SourceSmokeReceipts.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.EngineeringMessages.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.EngineeringRuns.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.DelegationPolicies.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.WorkPlanRevisions.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
    }

    private static async Task DeleteDiscoveryAsync(AppDbContext context, ProjectId project, CancellationToken cancellation)
    {
        await context.Specifications.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.InterviewMessages.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.InterviewSessions.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.AgentRoleModels.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.InferenceLeases.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.ProjectDrafts.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.HtmlArtifacts.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.TaskBuilds.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.KnowledgeSources.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
        await context.McpCapabilityGrants.Where(x => x.ProjectId == project).ExecuteDeleteAsync(cancellation);
    }

    // The run is kept, so its coordination history is too, but it may no longer start work on its own.
    private static async Task StopSourceCoordinationAsync(AppDbContext context, ProjectId project, DateTimeOffset now,
        CancellationToken cancellation)
    {
        var grants = await context.CoordinationGrants.Where(g => g.ProjectId == project &&
            g.Phase == CoordinationPhase.SourceAndReview &&
            (g.State == CoordinationGrantState.Proposed || g.State == CoordinationGrantState.Approved)).ToListAsync(cancellation);
        foreach (var grant in grants)
        {
            var history = await context.CoordinationIntents.Where(i => i.ProjectId == project && i.GrantId == grant.Id)
                .ToListAsync(cancellation);
            EfCoordinationPlanningLifecycleStore.Stop(context, grant, history, CoordinationStopReason.ScopeChanged, now);
        }
    }

    private static async Task DeleteJobsAsync(AppDbContext context, ProjectId project, WorkflowResetScope scope,
        CancellationToken cancellation)
    {
        List<string> kinds = [.. QualityJobs];
        if (scope >= WorkflowResetScope.Engineering)
        {
            kinds.AddRange(EngineeringJobs);
        }

        if (scope >= WorkflowResetScope.Plan)
        {
            kinds.Add(CoordinationPlanningJob.JobKind);
        }

        if (scope >= WorkflowResetScope.Discovery)
        {
            kinds.Add(DraftService.JobKind);
        }

        // Coordination history that is still present names its jobs.
        var kept = (await context.CoordinationIntents.Where(i => i.ProjectId == project).Select(i => i.JobId)
            .ToListAsync(cancellation)).Select(id => new JobId(id)).ToList();
        await JobTable.DeleteAsync(context, project, kinds, kept, cancellation);
    }
}
