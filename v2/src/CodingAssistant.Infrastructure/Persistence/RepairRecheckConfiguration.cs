using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class RepairRecheckConfiguration : IEntityTypeConfiguration<RepairRecheck>
{
    public void Configure(EntityTypeBuilder<RepairRecheck> entity)
    {
        entity.ToTable("repair_rechecks");
        entity.HasKey(r => r.Id);
        entity.Property(r => r.Id).HasConversion(Conversions.JobId).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(r => r.CycleId).HasConversion(Conversions.JobId).HasMaxLength(HexId.Length).HasColumnName("cycle_id");
        entity.Property(r => r.BindingSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("binding_sha256");
        entity.Property(r => r.VerdictsJson).HasMaxLength(200000).HasColumnName("verdicts_json");
        entity.Property(r => r.VerdictsSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("verdicts_sha256");
        entity.Property(r => r.CreatedUtc).HasColumnName("created_utc");
        entity.Property(r => r.CompletedUtc).HasColumnName("completed_utc");
        entity.Property(r => r.Revision).HasColumnName("revision").IsConcurrencyToken();
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<Job>().WithMany().HasForeignKey(r => r.Id).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<Job>().WithMany().HasForeignKey(r => r.CycleId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(r => r.CycleId).IsUnique().HasDatabaseName("ux_repair_rechecks_cycle");
        entity.HasIndex(r => new { r.ProjectId, r.CreatedUtc }).HasDatabaseName("ix_repair_rechecks_project_created");
    }
}
