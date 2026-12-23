using CodingAssistant.Application.Atlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of <c>project_guides</c>. Every read is scoped to the project.</summary>
internal sealed class EfProjectGuideStore(IDbContextFactory<AppDbContext> contexts) : IProjectGuideStore
{
    public async Task<ProjectGuide?> LatestAsync(ProjectId projectId, string importId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.ProjectGuides.AsNoTracking().Where(g => g.ProjectId == projectId && g.ImportId == importId)
            .OrderByDescending(g => g.CreatedUtc).ThenByDescending(g => g.Id).FirstOrDefaultAsync(cancellation);
    }

    public async Task<ProjectGuide?> FindAsync(ProjectId projectId, string guideId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.ProjectGuides.AsNoTracking()
            .SingleOrDefaultAsync(g => g.Id == guideId && g.ProjectId == projectId, cancellation);
    }

    public async Task<bool> TryAddAsync(ProjectGuide guide, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ProjectGuides.Add(guide);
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

    public async Task<ProjectGuide> UpdateAsync(ProjectId projectId, string guideId, Action<ProjectGuide> change,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var guide = await context.ProjectGuides.SingleOrDefaultAsync(g => g.Id == guideId && g.ProjectId == projectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        change(guide);
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await transaction.CommitAsync(cancellation);
        return guide;
    }

    public async Task<int> InterruptRunningAsync(DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var running = await context.ProjectGuides.Where(g => g.Status == ProjectGuideStatus.Running).ToListAsync(cancellation);
        running.ForEach(g => g.Interrupt(now));
        await context.SaveChangesAsync(cancellation);
        return running.Count;
    }
}

internal sealed class ProjectGuideConfiguration : IEntityTypeConfiguration<ProjectGuide>
{
    public void Configure(EntityTypeBuilder<ProjectGuide> entity)
    {
        entity.ToTable("project_guides");
        entity.HasKey(g => g.Id);
        entity.Property(g => g.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(g => g.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(g => g.ImportId).HasMaxLength(HexId.Length).HasColumnName("import_id");
        entity.Property(g => g.SourceRevision).HasMaxLength(Sha256Hex.Length).HasColumnName("source_revision");
        entity.Property(g => g.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(g => g.ModelDigest).HasMaxLength(Sha256Hex.Length).HasColumnName("model_digest");

        // Concurrency token: an owner stop and a late save cannot both apply.
        entity.Property(g => g.Status).AsCheckedText(entity, "project_guides", "status").IsConcurrencyToken();
        entity.Property(g => g.ErrorCode).HasMaxLength(80).HasColumnName("error_code");
        entity.Property(g => g.JobId).HasConversion(Conversions.JobId).HasMaxLength(HexId.Length).HasColumnName("job_id");
        entity.Property(g => g.SectionsJson).HasColumnName("sections_json");
        entity.Property(g => g.CreatedUtc).HasColumnName("created_utc");
        entity.Property(g => g.UpdatedUtc).HasColumnName("updated_utc");
        entity.Ignore(g => g.Sections);

        // One running guide per project.
        entity.HasIndex(g => g.ProjectId).IsUnique().HasFilter("status = 'Running'").HasDatabaseName("ix_project_guides_active");
        entity.HasIndex(g => new { g.ImportId, g.CreatedUtc }).HasDatabaseName("ix_project_guides_recent");
        entity.HasOne<Project>().WithMany().HasForeignKey(g => g.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<AtlasImport>().WithMany().HasForeignKey(g => g.ImportId).OnDelete(DeleteBehavior.Cascade);
    }
}
