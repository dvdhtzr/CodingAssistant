using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EfKnowledgeRetrievalStore(IDbContextFactory<AppDbContext> contexts) : IKnowledgeRetrievalStore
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
        var sources = await ReadSelectedAsync(context, projectId, selection, cancellation);
        await transaction.CommitAsync(cancellation);
        return sources;
    }

    internal static async Task<IReadOnlyList<KnowledgeSourceVersion>> ReadSelectedAsync(AppDbContext context,
        ProjectId projectId, IReadOnlyList<KnowledgeSourceSelection> selection, CancellationToken cancellation)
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
