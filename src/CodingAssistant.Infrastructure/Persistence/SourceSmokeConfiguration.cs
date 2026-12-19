using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class SourceSmokeConfiguration : IEntityTypeConfiguration<SourceSmokeReceipt>
{
    public void Configure(EntityTypeBuilder<SourceSmokeReceipt> entity)
    {
        entity.ToTable("source_smoke_receipts", table =>
        {
            table.HasCheckConstraint("ck_source_smoke_receipts_files", "source_files BETWEEN 1 AND 100");
            table.HasCheckConstraint("ck_source_smoke_receipts_cleanup", "cleanup_confirmed IN (0,1)");
            table.HasCheckConstraint("ck_source_smoke_receipts_lifecycle",
                "(state = 'Running' AND report_json IS NULL AND finished_utc IS NULL AND cleanup_confirmed = 0) OR " +
                "(state = 'Recorded' AND report_json IS NOT NULL AND finished_utc IS NOT NULL) OR " +
                "(state = 'Interrupted' AND report_json IS NULL AND finished_utc IS NOT NULL AND cleanup_confirmed = 0)");
        });
        entity.HasKey(r => r.Id);
        entity.Property(r => r.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(r => r.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(r => r.RequestId).HasMaxLength(HexId.Length).HasColumnName("request_id");
        entity.Property(r => r.PlanSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("plan_sha256");
        entity.Property(r => r.SourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("source_sha256");
        entity.Property(r => r.ScopeSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("scope_sha256");
        entity.Property(r => r.LineageSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("lineage_sha256");
        entity.Property(r => r.ReviewBindingSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("review_binding_sha256");
        entity.Property(r => r.ImageId).HasMaxLength(71).HasColumnName("image_id");
        entity.Property(r => r.ArchiveSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("archive_sha256");
        entity.Property(r => r.RunnerSourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("runner_source_sha256");
        entity.Property(r => r.SourceFiles).HasColumnName("source_files");
        entity.Property(r => r.State).AsCheckedText(entity, "source_smoke_receipts", "state").IsConcurrencyToken();
        entity.Property(r => r.ReportJson).HasMaxLength(16000).HasColumnName("report_json");
        entity.Property(r => r.CleanupConfirmed).HasColumnName("cleanup_confirmed");
        entity.Property(r => r.StartedUtc).HasColumnName("started_utc");
        entity.Property(r => r.FinishedUtc).HasColumnName("finished_utc");
        entity.Ignore(r => r.Pins);
        entity.HasIndex(r => r.RequestId).IsUnique();
        entity.HasIndex(r => r.ProjectId).IsUnique().HasFilter("cleanup_confirmed = 0").HasDatabaseName("ix_source_smoke_receipts_unresolved");
        entity.HasIndex(r => new { r.ProjectId, r.RunId, r.StartedUtc }).HasDatabaseName("ix_source_smoke_receipts_recent");
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(r => r.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}
