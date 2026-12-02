using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class TaskBuildConfiguration : IEntityTypeConfiguration<TaskBuild>
{
    public void Configure(EntityTypeBuilder<TaskBuild> entity)
    {
        entity.ToTable("task_builds");
        entity.HasKey(b => b.Id);
        entity.Property(b => b.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(b => b.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(b => b.RequestId).HasMaxLength(HexId.Length).HasColumnName("request_id");
        entity.Property(b => b.ContractSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("contract_sha256");
        entity.Property(b => b.ContractJson).HasMaxLength(TaskAgentContract.MaxBytes).HasColumnName("contract_json");
        entity.Property(b => b.Status).AsCheckedText(entity, "task_builds", "status").IsConcurrencyToken();
        entity.Property(b => b.CreatedUtc).HasColumnName("created_utc");
        entity.Property(b => b.UpdatedUtc).HasColumnName("updated_utc");
        entity.HasIndex(b => b.RequestId).IsUnique();
        entity.HasIndex(b => new { b.ProjectId, b.CreatedUtc }).HasDatabaseName("ix_task_builds_recent");
        entity.HasOne<Project>().WithMany().HasForeignKey(b => b.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TaskBuildEventConfiguration : IEntityTypeConfiguration<TaskBuildEvent>
{
    public void Configure(EntityTypeBuilder<TaskBuildEvent> entity)
    {
        entity.ToTable("task_build_events", t => t.HasCheckConstraint("ck_task_build_events_sequence", "sequence > 0"));
        entity.HasKey(e => new { e.BuildId, e.Sequence });
        entity.Property(e => e.BuildId).HasMaxLength(HexId.Length).HasColumnName("build_id");
        entity.Property(e => e.Sequence).ValueGeneratedNever().HasColumnName("sequence");
        entity.Property(e => e.Kind).HasMaxLength(60).HasColumnName("kind");
        entity.Property(e => e.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<TaskBuild>().WithMany().HasForeignKey(e => e.BuildId).OnDelete(DeleteBehavior.Cascade);
    }
}
