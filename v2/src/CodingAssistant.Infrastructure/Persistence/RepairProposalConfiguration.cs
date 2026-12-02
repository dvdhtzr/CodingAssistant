using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class RepairProposalConfiguration : IEntityTypeConfiguration<RepairProposal>
{
    public void Configure(EntityTypeBuilder<RepairProposal> entity)
    {
        entity.ToTable("repair_proposals", t => t.HasCheckConstraint("ck_repair_proposals_revision", "revision >= 0"));
        entity.HasKey(p => p.Id);
        entity.Property(p => p.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(p => p.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(p => p.ReviewId).HasConversion(Conversions.JobId).HasMaxLength(HexId.Length).HasColumnName("review_id");
        entity.Property(p => p.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(p => p.SnapshotJson).HasMaxLength(800000).HasColumnName("snapshot_json");
        entity.Property(p => p.SnapshotSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("snapshot_sha256");
        entity.Property(p => p.TriageJson).HasMaxLength(400000).HasColumnName("triage_json");
        entity.Property(p => p.TriageSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("triage_sha256");
        entity.Property(p => p.Revision).HasColumnName("revision").IsConcurrencyToken();
        entity.Property(p => p.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<Project>().WithMany().HasForeignKey(p => p.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<LeadReviewRun>().WithMany().HasForeignKey(p => p.ReviewId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(p => p.RunId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(p => p.ReviewId).IsUnique().HasDatabaseName("ux_repair_proposals_review");
        entity.HasIndex(p => new { p.ProjectId, p.CreatedUtc }).HasDatabaseName("ix_repair_proposals_project_created");
    }
}
