using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EfKnowledgeEvaluationPairPlanStore(IDbContextFactory<AppDbContext> contexts)
    : IKnowledgeEvaluationPairPlanStore
{
    public async Task<KnowledgeEvaluationPairPlanSnapshot> SaveDraftAsync(KnowledgeEvaluationPairPlan plan,
        CancellationToken cancellation)
    {
        var corpus = KnowledgeEvaluationCorpusCatalog.LoadFrozenLanguageExpertCorpus();
        plan.Require(corpus);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var existing = await context.KnowledgeEvaluationPairPlans.SingleOrDefaultAsync(row => row.PlanId == plan.PlanId, cancellation);
        if (existing is not null)
        {
            if (existing.PlanSha256 != plan.Digest())
                throw new DomainException(ErrorCode.IdempotencyConflict);
            return existing.Snapshot(corpus);
        }

        context.KnowledgeEvaluationPairPlans.Add(KnowledgeEvaluationPairPlanRow.From(plan));
        await context.SaveChangesAsync(cancellation);
        return new(plan, "Draft", null);
    }

    public async Task<KnowledgeEvaluationPairPlanSnapshot> ApproveAsync(string planId, string? confirmation,
        DateTimeOffset approvedUtc, CancellationToken cancellation)
    {
        if (!HexId.IsValid(planId) || approvedUtc.Offset != TimeSpan.Zero)
            throw new DomainException(ErrorCode.InvalidInput);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var row = await context.KnowledgeEvaluationPairPlans.SingleOrDefaultAsync(item => item.PlanId == planId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var corpus = KnowledgeEvaluationCorpusCatalog.LoadFrozenLanguageExpertCorpus();
        var plan = row.ToDomain(corpus);
        if (row.State == "Approved")
            return row.Snapshot(corpus);
        if (confirmation != plan.Confirmation())
            throw new DomainException(ErrorCode.ApprovalMismatch);
        row.State = "Approved";
        row.ApprovedUtc = approvedUtc;
        await context.SaveChangesAsync(cancellation);
        return row.Snapshot(corpus);
    }

    public async Task<KnowledgeEvaluationPairPlanSnapshot?> FindAsync(string planId, CancellationToken cancellation)
    {
        if (!HexId.IsValid(planId))
            throw new DomainException(ErrorCode.InvalidId);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var row = await context.KnowledgeEvaluationPairPlans.AsNoTracking()
            .SingleOrDefaultAsync(item => item.PlanId == planId, cancellation);
        return row?.Snapshot(KnowledgeEvaluationCorpusCatalog.LoadFrozenLanguageExpertCorpus());
    }
}
