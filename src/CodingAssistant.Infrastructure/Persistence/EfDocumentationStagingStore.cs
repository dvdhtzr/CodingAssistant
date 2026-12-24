using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Owner of <c>documentation_staging</c>. A read's event and the passages it produced are written in
/// one transaction, so staged documentation never exists without the evidence of its read.
/// </summary>
internal sealed class EfDocumentationStagingStore(IDbContextFactory<AppDbContext> contexts) : IDocumentationStagingStore
{
    public async Task<IReadOnlyList<StagedDocumentation>> StageAsync(ProjectId projectId, ActivityEvent read,
        Func<long, string, IReadOnlyList<StagedDocumentation>> passages, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(passages);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        if (!await context.Projects.AnyAsync(p => p.Id == projectId, cancellation))
        {
            throw new DomainException(ErrorCode.NotFound);
        }

        // The event first, because each passage cites its sequence and digest as evidence.
        ActivityLog.Append(context, read);
        await context.SaveChangesAsync(cancellation);

        var held = await context.DocumentationStaging.Where(row => row.ProjectId == projectId)
            .Select(row => row.ContentSha256).ToListAsync(cancellation);
        var added = passages(read.Sequence, KnowledgeCuration.EvidenceDigest(read))
            .Where(row => row.ProjectId == projectId)
            .GroupBy(row => row.ContentSha256, StringComparer.Ordinal)
            .Where(group => !held.Contains(group.Key, StringComparer.Ordinal))
            .Select(group => group.First())
            .ToList();

        context.DocumentationStaging.AddRange(added);
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            // Another act staged the same passage first. The read still happened and is recorded.
            throw new DomainException(ErrorCode.StaleRevision);
        }

        await transaction.CommitAsync(cancellation);
        return added;
    }

    public async Task<IReadOnlyList<StagedDocumentation>> ListAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.DocumentationStaging.AsNoTracking().Where(row => row.ProjectId == projectId)
            .OrderBy(row => row.CanonicalUrl).ThenBy(row => row.Ordinal).ToListAsync(cancellation);
    }

    public async Task<StagedDocumentation?> FindAsync(ProjectId projectId, string id, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.DocumentationStaging.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == id && row.ProjectId == projectId, cancellation);
    }

    public async Task<bool> DiscardAsync(ProjectId projectId, string id, ActivityEvent discarded,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(discarded);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var row = await context.DocumentationStaging
            .SingleOrDefaultAsync(entry => entry.Id == id && entry.ProjectId == projectId, cancellation);
        if (row is null)
        {
            return false;
        }

        context.DocumentationStaging.Remove(row);
        ActivityLog.Append(context, discarded);
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return true;
    }
}

internal sealed class StagedDocumentationConfiguration : IEntityTypeConfiguration<StagedDocumentation>
{
    public void Configure(EntityTypeBuilder<StagedDocumentation> entity)
    {
        entity.ToTable("documentation_staging");
        entity.HasKey(row => row.Id);
        entity.Property(row => row.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(row => row.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length)
            .HasColumnName("project_id");
        entity.Property(row => row.ProfileId).HasMaxLength(64).HasColumnName("profile_id");
        entity.Property(row => row.SnapshotJson).HasMaxLength(DocumentationSnapshot.MaximumMetadataBytes)
            .HasColumnName("snapshot_json");
        entity.Property(row => row.CanonicalUrl).HasMaxLength(DocumentationPath.MaximumUrlLength)
            .HasColumnName("canonical_url");
        entity.Property(row => row.Title).HasMaxLength(KnowledgeSourceApproval.MaximumTitleCharacters)
            .HasColumnName("title");
        entity.Property(row => row.Text).HasMaxLength(KnowledgeSourceApproval.MaximumSourceBytes).HasColumnName("text");
        entity.Property(row => row.ContentSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("content_sha256");
        entity.Property(row => row.Ordinal).HasColumnName("ordinal");
        entity.Property(row => row.ReadEventSequence).HasColumnName("read_event_sequence");
        entity.Property(row => row.ReadEventSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("read_event_sha256");
        entity.Property(row => row.RetrievedUtc).HasColumnName("retrieved_utc");
        entity.Property(row => row.CreatedUtc).HasColumnName("created_utc");

        // The same passage cannot be staged twice for one project, however often its page is read.
        entity.HasIndex(row => new { row.ProjectId, row.ContentSha256 }).IsUnique()
            .HasDatabaseName("ix_documentation_staging_content");
        entity.HasOne<Project>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
