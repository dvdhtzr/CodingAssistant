using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EfKnowledgeRetrievalStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock) : IKnowledgeRetrievalStore, IRoleKnowledgeRetrievalStore
{
    public async Task<IReadOnlyList<KnowledgeSourceVersion>> ReadSelectedAsync(ProjectId projectId,
        IReadOnlyList<KnowledgeSourceSelection> selection, CancellationToken cancellation)
    {
        if (selection.Count is < 1 or > KnowledgeRetrievalService.MaximumSources ||
            selection.Select(s => s.SourceId).Distinct(StringComparer.Ordinal).Count() != selection.Count)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var sources = await ReadSelectedAsync(context, projectId, selection, cancellation, clock.GetUtcNow());
        await transaction.CommitAsync(cancellation);
        return sources;
    }

    public async Task<IReadOnlyList<KnowledgeSourceVersion>> ReadRoleSelectedAsync(ProjectId projectId,
        RoleKnowledgeScope scope, IReadOnlyList<KnowledgeSourceSelection> selection, CancellationToken cancellation)
    {
        scope.Require();
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var sources = await ReadSelectedAsync(context, projectId, selection, cancellation, clock.GetUtcNow(), scope.Purpose);
        await transaction.CommitAsync(cancellation);
        return sources;
    }

    public async Task<IReadOnlyList<ActivityEvent>> ReadUsageAsync(ProjectId projectId, string proposalSha256,
        CancellationToken cancellation)
    {
        _ = Sha256Hex.Parse(proposalSha256);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == projectId &&
            e.ReferenceType == "ArchitectureDecision" && e.ReferenceId == proposalSha256 &&
            (e.Kind == "KnowledgeArchitectureContextUsed" || e.Kind == "KnowledgeArchitectureCitation"))
            .OrderBy(e => e.Sequence).Take(KnowledgeRanking.MaximumResults + 1).ToListAsync(cancellation);
    }

    internal static async Task<IReadOnlyList<KnowledgeSourceVersion>> ReadSelectedAsync(AppDbContext context,
        ProjectId projectId, IReadOnlyList<KnowledgeSourceSelection> selection, CancellationToken cancellation,
        DateTimeOffset now, KnowledgePurpose purpose = KnowledgePurpose.Architecture)
    {
        if (selection.Count is < 1 or > KnowledgeRetrievalService.MaximumSources ||
            selection.Select(s => s.SourceId).Distinct(StringComparer.Ordinal).Count() != selection.Count)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var sources = new List<KnowledgeSourceVersion>(selection.Count);
        foreach (var selected in selection.OrderBy(s => s.SourceId, StringComparer.Ordinal))
        {
            var source = await EfKnowledgeSourceStore.RequireCurrentAsync(context, projectId, selected.SourceId,
                selected.Version, selected.ApprovalSha256, cancellation);
            KnowledgeCuration.RequireUse(source.ProvenanceJson, KnowledgeCuration.Role(purpose), purpose, now);
            if (source.ProvenanceJson is { } json)
            {
                await EfKnowledgeSourceStore.RequireEvidenceAsync(context, projectId, KnowledgeCuration.Read(json), cancellation);
            }

            if (source.IndexState != KnowledgeIndexState.Published)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            var entries = source.ReadIndex();
            await EfKnowledgeIndexStore.RequireReceiptsAsync(context, source, entries, cancellation);
            sources.Add(source);
        }

        return sources.AsReadOnly();
    }
}
