using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class M1ControlPlanConfiguration : IEntityTypeConfiguration<M1ControlPlan>
{
    public void Configure(EntityTypeBuilder<M1ControlPlan> entity)
    {
        entity.ToTable("m1_control_plans", t => t.HasCheckConstraint("ck_m1_control_plans_version", "version > 0"));
        entity.HasKey(p => new { p.ProjectId, p.Version });
        entity.Property(p => p.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(p => p.Version).ValueGeneratedNever().HasColumnName("version");
        entity.Property(p => p.Summary).HasMaxLength(1500).HasColumnName("summary");
        entity.Property(p => p.PlanHash).HasMaxLength(Sha256Hex.Length).HasColumnName("plan_hash");
        entity.Property(p => p.Status).AsCheckedText(entity, "m1_control_plans", "status").IsConcurrencyToken();
        entity.Property(p => p.CreatedUtc).HasColumnName("created_utc");
        entity.Property(p => p.ApprovedUtc).HasColumnName("approved_utc");
        entity.Ignore(p => p.Model);
        entity.Ignore(p => p.ExecutionEnabled);
        entity.HasOne<Project>().WithMany().HasForeignKey(p => p.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class M1RunIntentConfiguration : IEntityTypeConfiguration<M1RunIntent>
{
    public void Configure(EntityTypeBuilder<M1RunIntent> entity)
    {
        entity.ToTable("m1_run_intents", t =>
        {
            t.HasCheckConstraint("ck_m1_run_intents_version", "plan_version > 0");
            t.HasCheckConstraint("ck_m1_run_intents_preview", "(execution_hash IS NULL) = (execution_json IS NULL)");
        });
        entity.HasKey(r => r.Id);
        entity.Property(r => r.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(r => r.PlanVersion).HasColumnName("plan_version");
        entity.Property(r => r.PlanHash).HasMaxLength(Sha256Hex.Length).HasColumnName("plan_hash");
        entity.Property(r => r.RequestId).HasMaxLength(HexId.Length).HasColumnName("request_id");
        entity.Property(r => r.State).AsCheckedText(entity, "m1_run_intents", "state").IsConcurrencyToken();
        entity.Property(r => r.ExecutionHash).HasMaxLength(Sha256Hex.Length).HasColumnName("execution_hash");
        entity.Property(r => r.ExecutionJson).HasMaxLength(12000).HasColumnName("execution_json");
        entity.Property(r => r.CreatedUtc).HasColumnName("created_utc");
        entity.Property(r => r.UpdatedUtc).HasColumnName("updated_utc");
        entity.Ignore(r => r.ExecutionEnabled);
        entity.HasIndex(r => r.RequestId).IsUnique();
        entity.HasIndex(r => new { r.ProjectId, r.CreatedUtc }).HasDatabaseName("ix_m1_run_intents_recent");
        entity.HasOne<M1ControlPlan>().WithMany().HasForeignKey(r => new { r.ProjectId, r.PlanVersion }).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class M1RunEventConfiguration : IEntityTypeConfiguration<M1RunEvent>
{
    public void Configure(EntityTypeBuilder<M1RunEvent> entity)
    {
        entity.ToTable("m1_run_events", t => t.HasCheckConstraint("ck_m1_run_events_sequence", "sequence > 0"));
        entity.HasKey(e => new { e.RunId, e.Sequence });
        entity.Property(e => e.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(e => e.Sequence).ValueGeneratedNever().HasColumnName("sequence");
        entity.Property(e => e.Kind).HasMaxLength(60).HasColumnName("kind");
        entity.Property(e => e.State).AsCheckedText(entity, "m1_run_events", "state");
        entity.Property(e => e.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<M1RunIntent>().WithMany().HasForeignKey(e => e.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}
