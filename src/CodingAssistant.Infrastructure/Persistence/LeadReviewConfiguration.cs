using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class LeadReviewConfiguration : IEntityTypeConfiguration<LeadReviewRun>
{
    public void Configure(EntityTypeBuilder<LeadReviewRun> entity)
    {
        entity.ToTable("lead_reviews");
        entity.HasKey(r => r.Id);
        entity.Property(r => r.Id).HasConversion(Conversions.JobId).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(r => r.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(r => r.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(r => r.ModelDigest).HasMaxLength(Sha256Hex.Length).HasColumnName("model_digest");
        entity.Property(r => r.SourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("source_sha256");
        entity.Property(r => r.PlanSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("plan_sha256");
        entity.Property(r => r.LineageSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("lineage_sha256");
        entity.Property(r => r.BindingSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("binding_sha256");
        entity.Property(r => r.State).AsCheckedText(entity, "lead_reviews", "state").IsConcurrencyToken();
        entity.Property(r => r.ReportsJson).HasMaxLength(800000).HasColumnName("reports_json");
        entity.Property(r => r.ReportsSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("reports_sha256");
        entity.Property(r => r.ErrorCode).HasMaxLength(60).HasColumnName("error_code");
        entity.Property(r => r.CreatedUtc).HasColumnName("created_utc");
        entity.Property(r => r.UpdatedUtc).HasColumnName("updated_utc");
        entity.HasOne<Job>().WithMany().HasForeignKey(r => r.Id).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(r => r.RunId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(r => r.ProjectId).IsUnique().HasFilter("state = 'Running'").HasDatabaseName("ux_lead_reviews_active");
        entity.HasIndex(r => new { r.ProjectId, r.CreatedUtc }).HasDatabaseName("ix_lead_reviews_project_created");
    }
}
