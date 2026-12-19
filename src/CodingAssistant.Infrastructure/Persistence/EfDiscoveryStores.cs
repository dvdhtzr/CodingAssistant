using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Discovery;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Skills;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Skills;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of <c>interview_sessions</c>, <c>interview_messages</c> and <c>specifications</c>.</summary>
internal sealed class EfInterviewStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock) : IInterviewStore
{
    public async Task<Interview> LoadAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        return await LoadAsync(context, projectId, cancellation);
    }

    public Task<T> UpdateAsync<T>(ProjectId projectId,
        Func<Interview, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation) =>
        UpdateCoreAsync(projectId, null, change, cancellation);

    public Task<T> UpdateWithRoleKnowledgeAsync<T>(ProjectId projectId, RoleKnowledgeEvidence evidence,
        Func<Interview, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation) =>
        UpdateCoreAsync(projectId, evidence, change, cancellation);

    public Task<T> UpdateCoordinatedAsync<T>(ProjectId projectId, CoordinationPlanningInvocation invocation,
        Func<Interview, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation) =>
        UpdateCoreAsync(projectId, null, change, cancellation, invocation);

    private async Task<T> UpdateCoreAsync<T>(ProjectId projectId, RoleKnowledgeEvidence? evidence,
        Func<Interview, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation,
        CoordinationPlanningInvocation? invocation = null)
    {
        using var timing = Ao4PerformanceDiagnostics.Start("store.interview");
        using var contextTiming = Ao4PerformanceDiagnostics.Start("store.interview.context-acquire");
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        contextTiming?.Stop();
        using var transactionTiming = Ao4PerformanceDiagnostics.Start("store.interview.transaction-begin");
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        transactionTiming?.Stop();
        if (evidence is not null)
        {
            if (evidence.Context.ProjectId != projectId || evidence.Context.Scope.Role != AgentRole.ProductOwner)
            {
                throw new DomainException(ErrorCode.AgentCapabilityDenied);
            }

            await EfRoleKnowledgeEvidence.RequireAsync(context, evidence, clock.GetUtcNow(), cancellation);
        }

        var work = invocation is null ? null :
            await EfCoordinationPlanningFence.RequireCommitAsync(context, projectId, invocation, clock.GetUtcNow(), cancellation);
        var interview = await LoadAsync(context, projectId, cancellation);
        var (result, activity) = change(interview);
        if (invocation is null)
        {
            await EfCoordinationConflictFence.RequireOrdinaryWriteAsync(context, projectId,
                interview.Added.Any(row => row is Specification), cancellation);
        }
        context.AddRange(interview.Added);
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
            throw new DomainException(ErrorCode.SpecificationConflict); // Approved or superseded concurrently.
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new DomainException(ErrorCode.StaleInterview); // Another turn or draft took the same slot.
        }

        foreach (var receipt in activity.Where(row => row.Kind == EfOptionalArtifactReceipt.Kind))
        {
            await EfOptionalArtifactReceipt.TryAppendAsync(context, projectId, receipt, cancellation);
        }

        await transaction.CommitAsync(cancellation);
        return result;
    }

    /// <summary>The interview module's own query, reused by modules that check the specification in their transaction.</summary>
    internal static async Task<Interview> LoadAsync(AppDbContext context, ProjectId projectId, CancellationToken cancellation)
    {
        var session = await context.InterviewSessions.SingleOrDefaultAsync(s => s.ProjectId == projectId, cancellation);
        var messages = await context.InterviewMessages.Where(m => m.ProjectId == projectId).ToListAsync(cancellation);
        var specifications = await context.Specifications.Where(s => s.ProjectId == projectId).ToListAsync(cancellation);
        return new Interview(projectId, session, messages, specifications);
    }
}

/// <summary>Owner of <c>skill_reviews</c> and <c>skill_uses</c>.</summary>
internal sealed class EfSkillStore(IDbContextFactory<AppDbContext> contexts) : ISkillStore
{
    public async Task<IReadOnlyList<SkillReviewEvent>> ReviewsAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.SkillReviews.AsNoTracking().Where(r => r.ProjectId == projectId)
            .OrderBy(r => r.SkillName).ThenBy(r => r.Revision).ToListAsync(cancellation);
    }

    public Task<bool> TryAddReviewAsync(SkillReviewEvent review, CancellationToken cancellation) =>
        TryInsertAsync(review, cancellation);

    public async Task<IReadOnlyList<SkillUse>> UsesAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.SkillUses.AsNoTracking().Where(u => u.ProjectId == projectId)
            .OrderBy(u => u.CreatedUtc).ThenBy(u => u.RequestId).ToListAsync(cancellation);
    }

    public Task<bool> TryAdmitAsync(SkillUse use, CancellationToken cancellation) => TryInsertAsync(use, cancellation);

    public async Task FinishAsync(SkillUse use, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var updated = await context.SkillUses
            .Where(u => u.ProjectId == use.ProjectId && u.RequestId == use.RequestId && u.Status == SkillUseStatus.Admitted &&
                u.ContextSha256 == use.ContextSha256 && u.Model == use.Model)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, use.Status).SetProperty(u => u.FinishedUtc, use.FinishedUtc),
                cancellation);
        if (updated != 1)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }
    }

    private async Task<bool> TryInsertAsync(object entity, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.Add(entity);
        try
        {
            await context.SaveChangesAsync(cancellation);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            return false;
        }
    }
}
