using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of immutable knowledge source versions. Only the latest authorized version is usable.</summary>
internal sealed class EfKnowledgeSourceStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock)
    : IKnowledgeSourceStore
{
    internal const int MaximumVersionsPerProject = 64;
    internal const int MaximumAuthorizedSources = 16;

    public async Task<KnowledgeSourceSummary> ApproveAsync(KnowledgeSourceDraft draft, string? confirmation,
        CancellationToken cancellation)
    {
        var source = KnowledgeSourceVersion.Approve(draft, confirmation, clock.GetUtcNow());
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        if (!await context.Projects.AnyAsync(p => p.Id == draft.ProjectId, cancellation))
        {
            throw new DomainException(ErrorCode.NotFound);
        }

        if (draft.Provenance is { } provenance)
        {
            KnowledgeCuration.RequireFresh(provenance, clock.GetUtcNow());
            await RequireEvidenceAsync(context, draft.ProjectId, provenance, cancellation);
        }

        var current = await LatestAsync(context, draft.ProjectId, draft.SourceId, cancellation);
        if (current is not null && current.ApprovalSha256 == source.ApprovalSha256)
        {
            current.RequireCurrent(source.ApprovalSha256);
            return Summary(current);
        }

        if ((current?.Version ?? 0) != draft.ExpectedVersion ||
            current?.ApprovalSha256 != draft.PreviousApprovalSha256)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        if (await context.KnowledgeSources.CountAsync(s => s.ProjectId == draft.ProjectId, cancellation) >=
            MaximumVersionsPerProject)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        if (current?.IsAuthorized != true && await context.KnowledgeSources.CountAsync(s =>
            s.ProjectId == draft.ProjectId && s.SupersededUtc == null && s.RevokedUtc == null, cancellation) >=
            MaximumAuthorizedSources)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        if (current is not null)
        {
            current.Supersede(source, clock.GetUtcNow());
            // Release the filtered unique current-version key inside the same transaction before inserting.
            await SaveAsync(context, cancellation);
        }

        context.KnowledgeSources.Add(source);
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
        return Summary(source);
    }

    public async Task<IReadOnlyList<KnowledgeSourceSummary>> ListAsync(ProjectId projectId,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        if (!await context.Projects.AnyAsync(p => p.Id == projectId, cancellation))
        {
            throw new DomainException(ErrorCode.NotFound);
        }

        return await context.KnowledgeSources.AsNoTracking()
            .Where(s => s.ProjectId == projectId && s.SupersededUtc == null)
            .OrderBy(s => s.SourceId)
            .Select(s => new KnowledgeSourceSummary(s.SourceId, s.Version, s.Title, s.SourceSha256,
                s.ApprovalSha256, s.Model, s.ModelDigest, s.ApprovedUtc, s.RevokedUtc == null, s.IndexState.ToString(), s.IndexSha256, s.ProvenanceJson))
            .ToListAsync(cancellation);
    }

    public async Task<KnowledgeSourceVersion> RequireCurrentAsync(ProjectId projectId, string sourceId, int version,
        string approvalSha256, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await RequireCurrentAsync(context, projectId, sourceId, version, approvalSha256, cancellation);
    }

    public async Task RevokeAsync(ProjectId projectId, string sourceId, int version, string approvalSha256,
        string? confirmation, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var source = await RequireCurrentAsync(context, projectId, sourceId, version, approvalSha256, cancellation);
        source.Revoke(confirmation, clock.GetUtcNow());
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    internal static async Task<KnowledgeSourceVersion> RequireCurrentAsync(AppDbContext context, ProjectId projectId,
        string sourceId, int version, string approvalSha256, CancellationToken cancellation)
    {
        _ = ProjectId.Parse(projectId.Value);
        _ = HexId.Require(sourceId);
        _ = Sha256Hex.Parse(approvalSha256);
        var source = await LatestAsync(context, projectId, sourceId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        if (source.Version != version)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        source.RequireCurrent(approvalSha256);
        return source;
    }

    private static Task<KnowledgeSourceVersion?> LatestAsync(AppDbContext context, ProjectId projectId,
        string sourceId, CancellationToken cancellation) =>
        context.KnowledgeSources.SingleOrDefaultAsync(s => s.ProjectId == projectId &&
            s.SourceId == sourceId && s.SupersededUtc == null, cancellation);

    private static KnowledgeSourceSummary Summary(KnowledgeSourceVersion s) =>
        new(s.SourceId, s.Version, s.Title, s.SourceSha256, s.ApprovalSha256, s.Model, s.ModelDigest,
            s.ApprovedUtc, s.IsAuthorized, s.IndexState.ToString(), s.IndexSha256, s.ProvenanceJson);

    internal static async Task RequireEvidenceAsync(AppDbContext context, ProjectId projectId,
        KnowledgeProvenance provenance, CancellationToken cancellation)
    {
        if (provenance.Evidence.Count == 0)
        {
            KnowledgeCuration.RequireEvidence(projectId, provenance, []);
            return;
        }

        var sequences = provenance.Evidence.Select(e => e.Sequence).ToArray();
        var rows = await context.ActivityEvents.AsNoTracking().Where(e =>
            e.ProjectId == projectId && sequences.Contains(e.Sequence)).ToListAsync(cancellation);
        KnowledgeCuration.RequireEvidence(projectId, provenance, rows);
    }

    internal static async Task SaveAsync(AppDbContext context, CancellationToken cancellation)
    {
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
    }
}

internal sealed class KnowledgeSourceConfiguration : IEntityTypeConfiguration<KnowledgeSourceVersion>
{
    public void Configure(EntityTypeBuilder<KnowledgeSourceVersion> entity)
    {
        entity.ToTable("knowledge_sources");
        entity.HasKey(s => new { s.ProjectId, s.SourceId, s.Version });
        entity.Property(s => s.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(s => s.SourceId).HasMaxLength(HexId.Length).HasColumnName("source_id");
        entity.Property(s => s.Version).HasColumnName("version");
        entity.Property(s => s.PreviousApprovalSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("previous_approval_sha256");
        entity.Property(s => s.Title).HasMaxLength(KnowledgeSourceApproval.MaximumTitleCharacters).HasColumnName("title");
        entity.Property(s => s.Text).HasMaxLength(KnowledgeSourceApproval.MaximumSourceBytes).HasColumnName("content");
        entity.Property(s => s.SourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("source_sha256");
        entity.Property(s => s.ApprovalSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("approval_sha256");
        entity.Property(s => s.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(s => s.ModelDigest).HasMaxLength(Sha256Hex.Length).HasColumnName("model_digest");
        entity.Property(s => s.ApprovedUtc).HasColumnName("approved_utc");
        entity.Property(s => s.SupersededUtc).HasColumnName("superseded_utc");
        entity.Property(s => s.RevokedUtc).HasColumnName("revoked_utc");
        entity.Property(s => s.Revision).IsConcurrencyToken().HasColumnName("revision");
        entity.Property(s => s.IndexRequestId).HasMaxLength(HexId.Length).HasColumnName("index_request_id");
        entity.Property(s => s.IndexState).AsCheckedText(entity, "knowledge_sources", "index_state");
        entity.Property(s => s.IndexStartedUtc).HasColumnName("index_started_utc");
        entity.Property(s => s.IndexFinishedUtc).HasColumnName("index_finished_utc");
        entity.Property(s => s.IndexJson).HasColumnName("index_json");
        entity.Property(s => s.IndexSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("index_sha256");
        entity.Property(s => s.ProvenanceJson).HasMaxLength(KnowledgeCuration.MaximumMetadataBytes).HasColumnName("provenance_json");
        entity.Ignore(s => s.IsAuthorized);
        entity.HasIndex(s => new { s.ProjectId, s.SourceId }).IsUnique().HasFilter("superseded_utc IS NULL");
        entity.HasOne<Project>().WithMany().HasForeignKey(s => s.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
