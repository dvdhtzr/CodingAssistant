using CodingAssistant.Application.Reviews;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Domain.Reviews;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of <c>project_reviews</c>. Every read is scoped to the project.</summary>
internal sealed class EfProjectReviewStore(IDbContextFactory<AppDbContext> contexts) : IProjectReviewStore
{
    public async Task<IReadOnlyList<ProjectReview>> ListAsync(ProjectId projectId, string importId, int limit, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.ProjectReviews.AsNoTracking().Where(c => c.ProjectId == projectId && c.ImportId == importId)
            .OrderByDescending(c => c.CreatedUtc).ThenByDescending(c => c.Id).Take(limit).ToListAsync(cancellation);
    }

    public async Task<ProjectReview?> FindAsync(ProjectId projectId, string reviewId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.ProjectReviews.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == reviewId && c.ProjectId == projectId, cancellation);
    }

    public async Task<bool> TryAddAsync(ProjectReview review, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ProjectReviews.Add(review);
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

    public async Task<ProjectReview> UpdateAsync(ProjectId projectId, string reviewId, Action<ProjectReview> update,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var review = await context.ProjectReviews.SingleOrDefaultAsync(c => c.Id == reviewId && c.ProjectId == projectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        update(review);
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await transaction.CommitAsync(cancellation);
        return review;
    }

    public async Task InterruptRunningAsync(DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var running = await context.ProjectReviews.Where(c => c.Status == ProjectReviewStatus.Running).ToListAsync(cancellation);
        running.ForEach(c => c.Interrupt(now));
        await context.SaveChangesAsync(cancellation);
    }
}

internal sealed class ProjectReviewConfiguration : IEntityTypeConfiguration<ProjectReview>
{
    public void Configure(EntityTypeBuilder<ProjectReview> entity)
    {
        entity.ToTable("project_reviews");
        entity.HasKey(c => c.Id);
        entity.Property(c => c.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(c => c.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(c => c.ImportId).HasMaxLength(HexId.Length).HasColumnName("import_id");
        entity.Property(c => c.SourceRevision).HasMaxLength(Sha256Hex.Length).HasColumnName("source_revision");
        entity.Property(c => c.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(c => c.ModelDigest).HasMaxLength(Sha256Hex.Length).HasColumnName("model_digest");

        // Concurrency token: an owner stop and a late save cannot both apply.
        entity.Property(c => c.Status).AsCheckedText(entity, "project_reviews", "status").IsConcurrencyToken();
        entity.Property(c => c.ErrorCode).HasMaxLength(80).HasColumnName("error_code");
        entity.Property(c => c.JobId).HasConversion(Conversions.JobId).HasMaxLength(HexId.Length).HasColumnName("job_id");
        entity.Property(c => c.Request).HasMaxLength(ReviewRules.MaxRequest).HasColumnName("request");
        entity.Property(c => c.Summary).HasMaxLength(ReviewRules.MaxSummary).HasColumnName("summary");
        entity.Property(c => c.ClaimsJson).HasColumnName("claims_json");
        entity.Property(c => c.FindingsJson).HasColumnName("findings_json");
        entity.Property(c => c.VerdictsJson).HasColumnName("verdicts_json");
        entity.Property(c => c.CreatedUtc).HasColumnName("created_utc");
        entity.Property(c => c.UpdatedUtc).HasColumnName("updated_utc");
        entity.Ignore(c => c.Claims);
        entity.Ignore(c => c.Findings);
        entity.Ignore(c => c.Verdicts);

        // One running review per project.
        entity.HasIndex(c => c.ProjectId).IsUnique().HasFilter("status = 'Running'").HasDatabaseName("ix_project_reviews_active");
        entity.HasIndex(c => new { c.ImportId, c.CreatedUtc }).HasDatabaseName("ix_project_reviews_recent");
        entity.HasOne<Project>().WithMany().HasForeignKey(c => c.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<AtlasImport>().WithMany().HasForeignKey(c => c.ImportId).OnDelete(DeleteBehavior.Cascade);
    }
}
