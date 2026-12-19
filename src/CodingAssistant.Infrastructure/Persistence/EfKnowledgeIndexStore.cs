using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Knowledge;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Publishes only complete indexes backed by accepted, exact local embedding leases.</summary>
internal sealed class EfKnowledgeIndexStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock)
    : IKnowledgeIndexStore
{
    public async Task<KnowledgeSourceVersion> BeginAsync(KnowledgeIndexRequest request, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var source = await CurrentAsync(context, request, cancellation);
        source.BeginIndex(request.RequestId, request.Confirmation, clock.GetUtcNow());
        await EfKnowledgeSourceStore.SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
        return source;
    }

    public async Task<KnowledgeSourceVersion> RequireIndexingAsync(KnowledgeIndexRequest request, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var source = await CurrentAsync(context, request, cancellation);
        source.RequireIndexing(request.RequestId);
        return source;
    }

    public async Task PublishAsync(KnowledgeIndexRequest request, IReadOnlyList<KnowledgeIndexEntry> entries,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var source = await CurrentAsync(context, request, cancellation);
        source.RequireIndexing(request.RequestId);
        // Validate shape and hashes before querying leases.
        _ = KnowledgeIndexProtocol.Validate(source, entries);
        await RequireReceiptsAsync(context, source, entries, cancellation);
        source.PublishIndex(request.RequestId, entries, clock.GetUtcNow());
        await EfKnowledgeSourceStore.SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    internal static async Task RequireReceiptsAsync(AppDbContext context, KnowledgeSourceVersion source,
        IReadOnlyList<KnowledgeIndexEntry> entries, CancellationToken cancellation)
    {
        foreach (var entry in entries)
        {
            if (!await context.InferenceLeases.AnyAsync(lease =>
                lease.Id == entry.LeaseId && lease.ProjectId == source.ProjectId &&
                lease.Role == AgentRole.SolutionArchitect && lease.ReferenceId == "knowledge:" + entry.RequestId &&
                lease.SourceSha256 == entry.TextSha256 && lease.Model == source.Model &&
                lease.State == InferenceLeaseState.ResponseAccepted && lease.ModelDigest == source.ModelDigest &&
                lease.ResponseSha256 == entry.VectorSha256 &&
                context.ActivityEvents.Any(e => e.ProjectId == source.ProjectId && e.ReferenceType == "OllamaRequest" &&
                    e.ReferenceId == lease.Id && e.Kind == "OllamaResponseAccepted" &&
                    e.Actor == ActivityActor.SolutionArchitect && e.Origin == ActivityOrigin.HostObservation &&
                    e.SourceSha256 == entry.TextSha256 && e.Model == source.Model), cancellation))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }
    }

    public async Task StopAsync(KnowledgeIndexRequest request, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var source = await context.KnowledgeSources.SingleOrDefaultAsync(s => s.ProjectId == request.ProjectId &&
            s.SourceId == request.SourceId && s.Version == request.Version &&
            s.ApprovalSha256 == request.ApprovalSha256 && s.IndexRequestId == request.RequestId, cancellation);
        if (source?.IndexState != KnowledgeIndexState.Indexing)
        {
            return;
        }

        source.StopIndex(request.RequestId, interrupted: false, clock.GetUtcNow());
        await EfKnowledgeSourceStore.SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public async Task RecoverAsync(CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var interrupted = await context.KnowledgeSources.Where(s => s.IndexState == KnowledgeIndexState.Indexing)
            .ToListAsync(cancellation);
        foreach (var source in interrupted)
        {
            source.StopIndex(source.IndexRequestId!, interrupted: true, clock.GetUtcNow());
        }

        await EfKnowledgeSourceStore.SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    private async Task<KnowledgeSourceVersion> CurrentAsync(AppDbContext context, KnowledgeIndexRequest request,
        CancellationToken cancellation)
    {
        var source = await EfKnowledgeSourceStore.RequireCurrentAsync(context, request.ProjectId, request.SourceId,
            request.Version, request.ApprovalSha256, cancellation);
        if (source.ProvenanceJson is { } json)
        {
            var provenance = KnowledgeCuration.Read(json);
            KnowledgeCuration.RequireFresh(provenance, clock.GetUtcNow());
            await EfKnowledgeSourceStore.RequireEvidenceAsync(context, source.ProjectId, provenance, cancellation);
        }

        return source;
    }
}
