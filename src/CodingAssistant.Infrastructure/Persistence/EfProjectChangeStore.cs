using CodingAssistant.Application.Changes;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Changes;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of <c>project_changes</c>. Every read is scoped to the project.</summary>
internal sealed class EfProjectChangeStore(IDbContextFactory<AppDbContext> contexts) : IProjectChangeStore
{
    public async Task<IReadOnlyList<ProjectChange>> ListAsync(ProjectId projectId, string importId, int limit, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.ProjectChanges.AsNoTracking().Where(c => c.ProjectId == projectId && c.ImportId == importId)
            .OrderByDescending(c => c.CreatedUtc).ThenByDescending(c => c.Id).Take(limit).ToListAsync(cancellation);
    }

    public async Task<ProjectChange?> FindAsync(ProjectId projectId, string changeId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.ProjectChanges.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == changeId && c.ProjectId == projectId, cancellation);
    }

    public async Task<bool> TryAddAsync(ProjectChange change, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ProjectChanges.Add(change);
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

    public async Task<ProjectChange> UpdateAsync(ProjectId projectId, string changeId, Action<ProjectChange> update,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var change = await context.ProjectChanges.SingleOrDefaultAsync(c => c.Id == changeId && c.ProjectId == projectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        update(change);
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await transaction.CommitAsync(cancellation);
        return change;
    }

    public async Task InterruptRunningAsync(DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var running = await context.ProjectChanges.Where(c => c.Status == ProjectChangeStatus.Running).ToListAsync(cancellation);
        running.ForEach(c => c.Interrupt(now));
        await context.SaveChangesAsync(cancellation);
    }
}

internal sealed class ProjectChangeConfiguration : IEntityTypeConfiguration<ProjectChange>
{
    public void Configure(EntityTypeBuilder<ProjectChange> entity)
    {
        entity.ToTable("project_changes");
        entity.HasKey(c => c.Id);
        entity.Property(c => c.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(c => c.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(c => c.ImportId).HasMaxLength(HexId.Length).HasColumnName("import_id");
        entity.Property(c => c.SourceRevision).HasMaxLength(Sha256Hex.Length).HasColumnName("source_revision");
        entity.Property(c => c.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(c => c.ModelDigest).HasMaxLength(Sha256Hex.Length).HasColumnName("model_digest");

        // Concurrency token: an owner stop and a late save cannot both apply.
        entity.Property(c => c.Status).AsCheckedText(entity, "project_changes", "status").IsConcurrencyToken();
        entity.Property(c => c.ErrorCode).HasMaxLength(80).HasColumnName("error_code");
        entity.Property(c => c.JobId).HasConversion(Conversions.JobId).HasMaxLength(HexId.Length).HasColumnName("job_id");
        entity.Property(c => c.Request).HasMaxLength(ChangeRules.MaxRequest).HasColumnName("request");
        entity.Property(c => c.Summary).HasMaxLength(ChangeRules.MaxSummary).HasColumnName("summary");
        entity.Property(c => c.EditsJson).HasColumnName("edits_json");
        entity.Property(c => c.Patch).HasColumnName("patch");
        entity.Property(c => c.PatchSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("patch_sha256");
        entity.Property(c => c.CreatedUtc).HasColumnName("created_utc");
        entity.Property(c => c.UpdatedUtc).HasColumnName("updated_utc");
        entity.Ignore(c => c.Edits);

        // One running change per project.
        entity.HasIndex(c => c.ProjectId).IsUnique().HasFilter("status = 'Running'").HasDatabaseName("ix_project_changes_active");
        entity.HasIndex(c => new { c.ImportId, c.CreatedUtc }).HasDatabaseName("ix_project_changes_recent");
        entity.HasOne<Project>().WithMany().HasForeignKey(c => c.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<AtlasImport>().WithMany().HasForeignKey(c => c.ImportId).OnDelete(DeleteBehavior.Cascade);
    }
}
