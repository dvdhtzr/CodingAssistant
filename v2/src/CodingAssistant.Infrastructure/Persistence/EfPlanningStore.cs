using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Planning;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Owner of <c>architecture_decisions</c> and <c>implementation_plans</c>. The latest specification
/// comes from the Discovery module's own query (<see cref="EfInterviewStore.LoadAsync(AppDbContext, ProjectId, CancellationToken)"/>)
/// on the same context and transaction, so checks and writes see one consistent state.
/// </summary>
internal sealed class EfPlanningStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock) : IPlanningStore
{
    public async Task<PlanningState> LoadAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        return await LoadAsync(context, projectId, cancellation);
    }

    public Task<T> UpdateAsync<T>(ProjectId projectId, ErrorCode conflict,
        Func<PlanningState, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation) =>
        UpdateCoreAsync(projectId, conflict, null, null, change, cancellation);

    public Task<T> UpdateWithKnowledgeAsync<T>(ProjectId projectId, KnowledgeProposalEvidence evidence,
        Func<PlanningState, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation) =>
        UpdateCoreAsync(projectId, ErrorCode.StaleDecision, evidence, null, change, cancellation);

    public Task<T> UpdateWithRoleKnowledgeAsync<T>(ProjectId projectId, RoleKnowledgeEvidence evidence,
        Func<PlanningState, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation) =>
        UpdateCoreAsync(projectId, ErrorCode.StaleImplementationPlan, null, evidence, change, cancellation);

    public Task<T> UpdateCoordinatedAsync<T>(ProjectId projectId, ErrorCode conflict, CoordinationPlanningInvocation invocation,
        Func<PlanningState, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation) =>
        UpdateCoreAsync(projectId, conflict, null, null, change, cancellation, invocation);

    private async Task<T> UpdateCoreAsync<T>(ProjectId projectId, ErrorCode conflict, KnowledgeProposalEvidence? evidence,
        RoleKnowledgeEvidence? roleEvidence,
        Func<PlanningState, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation,
        CoordinationPlanningInvocation? invocation = null)
    {
        using var timing = Ao4PerformanceDiagnostics.Start("store.planning");
        using var contextTiming = Ao4PerformanceDiagnostics.Start("store.planning.context-acquire");
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        contextTiming?.Stop();
        using var transactionTiming = Ao4PerformanceDiagnostics.Start("store.planning.transaction-begin");
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        transactionTiming?.Stop();
        if (evidence is not null)
        {
            await RequireKnowledgeAsync(context, projectId, evidence, cancellation);
        }

        if (roleEvidence is not null)
        {
            if (roleEvidence.Context.ProjectId != projectId || roleEvidence.Context.Scope.Role != AgentRole.TechnicalLead)
            {
                throw new DomainException(ErrorCode.AgentCapabilityDenied);
            }

            await EfRoleKnowledgeEvidence.RequireAsync(context, roleEvidence, clock.GetUtcNow(), cancellation);
        }

        var work = invocation is null ? null :
            await EfCoordinationPlanningFence.RequireCommitAsync(context, projectId, invocation, clock.GetUtcNow(), cancellation);
        var state = await LoadAsync(context, projectId, cancellation);
        var (result, activity) = change(state);
        if (invocation is null)
        {
            await EfCoordinationConflictFence.RequireOrdinaryWriteAsync(context, projectId,
                state.Added.Any(row => row is ArchitectureDecision or ImplementationPlan), cancellation);
        }
        context.AddRange(state.Added);
        if (work is not null)
        {
            EfCoordinationPlanningFence.CompleteArtifact(context, work, result, invocation!, clock.GetUtcNow());
        }
        context.ActivityEvents.AddRange(activity.Where(row => row.Kind != EfOptionalArtifactReceipt.Kind));
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(conflict); // Reviewed, approved or superseded concurrently.
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new DomainException(conflict); // Another proposal took the same revision.
        }

        foreach (var receipt in activity.Where(row => row.Kind == EfOptionalArtifactReceipt.Kind))
        {
            await EfOptionalArtifactReceipt.TryAppendAsync(context, projectId, receipt, cancellation);
        }

        await transaction.CommitAsync(cancellation);
        return result;
    }

    private async Task RequireKnowledgeAsync(AppDbContext context, ProjectId projectId,
        KnowledgeProposalEvidence evidence, CancellationToken cancellation)
    {
        var sources = await EfKnowledgeRetrievalStore.ReadSelectedAsync(context, projectId, evidence.Selection, cancellation, clock.GetUtcNow());
        if (evidence.Search.Citations.Count is < 1 or > KnowledgeRanking.MaximumResults ||
            sources.Any(s => s.Model != evidence.Search.Model || s.ModelDigest != evidence.Search.ModelDigest))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        foreach (var citation in evidence.Search.Citations)
        {
            var source = sources.SingleOrDefault(s => s.SourceId == citation.SourceId);
            if (source is null || source.Version != citation.Version || source.ApprovalSha256 != citation.ApprovalSha256 ||
                source.SourceSha256 != citation.SourceSha256 || source.IndexSha256 != citation.IndexSha256 ||
                !KnowledgeChunker.Split(projectId, source.SourceId, source.Text).Any(c =>
                    c.Offset == citation.Offset && c.TextSha256 == citation.TextSha256 && c.Text == citation.Text))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }

        if (!await context.InferenceLeases.AnyAsync(l => l.ProjectId == projectId &&
            l.Id == evidence.Search.QueryLeaseId && l.Role == AgentRole.SolutionArchitect &&
            l.ReferenceId.StartsWith("knowledge:") && l.SourceSha256 == evidence.Search.QuerySha256 &&
            l.Model == evidence.Search.Model && l.ModelDigest == evidence.Search.ModelDigest &&
            l.State == InferenceLeaseState.ResponseAccepted && l.ResponseSha256 != null, cancellation) ||
            !await context.InferenceLeases.AnyAsync(l => l.ProjectId == projectId &&
                l.Id == evidence.ArchitectLeaseId && l.Role == AgentRole.SolutionArchitect &&
                l.ReferenceId == evidence.ArchitectReference && l.SourceSha256 == evidence.ContextSha256 &&
                l.Model == evidence.ArchitectModel && l.ModelDigest == evidence.ArchitectModelDigest &&
                l.State == InferenceLeaseState.ResponseAccepted && l.ResponseSha256 == evidence.ArchitectResponseSha256,
                cancellation))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    /// <summary>The planning module's own query, reused by modules that check the plan in their transaction.</summary>
    internal static async Task<PlanningState> LoadAsync(AppDbContext context, ProjectId projectId, CancellationToken cancellation)
    {
        var interview = await EfInterviewStore.LoadAsync(context, projectId, cancellation);
        var decisions = await context.ArchitectureDecisions.Where(d => d.ProjectId == projectId).ToListAsync(cancellation);
        var plans = await context.ImplementationPlans.Where(p => p.ProjectId == projectId).ToListAsync(cancellation);
        return new PlanningState(projectId, interview.LatestSpecification, decisions, plans);
    }
}
