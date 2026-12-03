using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EngineeringRunConfiguration : IEntityTypeConfiguration<EngineeringRun>
{
    public void Configure(EntityTypeBuilder<EngineeringRun> entity)
    {
        entity.ToTable("engineering_runs");
        entity.HasKey(r => r.Id);
        entity.Property(r => r.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(r => r.PlanRevision).HasColumnName("plan_revision");
        entity.Property(r => r.PlanSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("plan_sha256");
        entity.Property(r => r.SpecificationVersion).HasColumnName("specification_version");
        entity.Property(r => r.SpecificationSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("specification_sha256");
        entity.Property(r => r.ArchitectureSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("architecture_sha256");
        entity.Property(r => r.Model).HasMaxLength(160).HasColumnName("model");

        // Concurrency token: an owner stop and a late save cannot both apply.
        entity.Property(r => r.Status).AsCheckedText(entity, "engineering_runs", "status").IsConcurrencyToken();
        entity.Property(r => r.Phase).HasMaxLength(120).HasColumnName("phase");
        entity.Property(r => r.Strategy).HasMaxLength(16).HasDefaultValue("Primary").HasColumnName("strategy");
        entity.Property(r => r.ErrorCode).HasMaxLength(80).HasColumnName("error_code");
        entity.Property(r => r.JobId).HasConversion(Conversions.JobId).HasMaxLength(HexId.Length).HasColumnName("job_id");
        entity.Property(r => r.CreatedUtc).HasColumnName("created_utc");
        entity.Property(r => r.UpdatedUtc).HasColumnName("updated_utc");

        // One running run per project (v1 engineering_run_active).
        entity.HasIndex(r => r.ProjectId).IsUnique().HasFilter("status = 'Running'").HasDatabaseName("ix_engineering_runs_active");
        entity.HasIndex(r => new { r.ProjectId, r.CreatedUtc }).HasDatabaseName("ix_engineering_runs_recent");
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EngineeringRunTaskConfiguration : IEntityTypeConfiguration<EngineeringRunTask>
{
    public void Configure(EntityTypeBuilder<EngineeringRunTask> entity)
    {
        entity.ToTable("engineering_run_tasks");
        entity.HasKey(t => new { t.RunId, t.WorkItemId });
        entity.Property(t => t.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(t => t.WorkItemId).HasMaxLength(48).HasColumnName("work_item_id");
        entity.Property(t => t.Ordinal).HasColumnName("ordinal");
        entity.Property(t => t.Title).HasMaxLength(120).HasColumnName("title");
        entity.Property(t => t.Status).AsCheckedText(entity, "engineering_run_tasks", "status");
        entity.Property(t => t.Summary).HasMaxLength(1600).HasColumnName("summary");
        entity.Property(t => t.StartedUtc).HasColumnName("started_utc");
        entity.Property(t => t.CompletedUtc).HasColumnName("completed_utc");
        entity.HasIndex(t => new { t.RunId, t.Ordinal }).IsUnique();
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(t => t.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EngineeringRunEventConfiguration : IEntityTypeConfiguration<EngineeringRunEvent>
{
    public void Configure(EntityTypeBuilder<EngineeringRunEvent> entity)
    {
        entity.ToTable("engineering_run_events", t => t.HasCheckConstraint("ck_engineering_run_events_sequence", "sequence > 0"));
        entity.HasKey(e => new { e.RunId, e.Sequence });
        entity.Property(e => e.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(e => e.Sequence).ValueGeneratedNever().HasColumnName("sequence");
        entity.Property(e => e.Kind).HasMaxLength(80).HasColumnName("kind");
        entity.Property(e => e.Detail).HasMaxLength(180).HasColumnName("detail");
        entity.Property(e => e.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(e => e.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EngineeringRunFileConfiguration : IEntityTypeConfiguration<EngineeringRunFile>
{
    public void Configure(EntityTypeBuilder<EngineeringRunFile> entity)
    {
        entity.ToTable("engineering_run_files");
        entity.HasKey(f => new { f.RunId, f.Path });
        entity.Property(f => f.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");

        // Paths are unique ignoring case, as in v1 (COLLATE NOCASE).
        entity.Property(f => f.Path).HasMaxLength(140).UseCollation("NOCASE").HasColumnName("path");
        entity.Property(f => f.Purpose).HasMaxLength(240).HasColumnName("purpose");
        entity.Property(f => f.Content).HasMaxLength(EngineeringLimits.MaxFileCharacters + 1).HasColumnName("content");
        entity.Property(f => f.Sha256).HasMaxLength(Sha256Hex.Length).HasColumnName("sha256");
        entity.Property(f => f.WorkItemId).HasMaxLength(48).HasColumnName("work_item_id");
        entity.Property(f => f.UpdatedUtc).HasColumnName("updated_utc");
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(f => f.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EngineeringMessageConfiguration : IEntityTypeConfiguration<EngineeringMessage>
{
    public void Configure(EntityTypeBuilder<EngineeringMessage> entity)
    {
        entity.ToTable("engineering_messages");
        entity.HasKey(m => m.Sequence);
        entity.Property(m => m.Sequence).ValueGeneratedOnAdd().HasColumnName("sequence");
        entity.Property(m => m.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(m => m.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(m => m.WorkItemId).HasMaxLength(48).HasColumnName("work_item_id");
        entity.Property(m => m.Kind).AsCheckedText(entity, "engineering_messages", "kind");
        entity.Property(m => m.From).AsCheckedText(entity, "engineering_messages", "from_role");
        entity.Property(m => m.To).AsCheckedText(entity, "engineering_messages", "to_role");
        entity.Property(m => m.PlanRevision).HasColumnName("plan_revision");
        entity.Property(m => m.PlanSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("plan_sha256");
        entity.Property(m => m.SpecificationVersion).HasColumnName("specification_version");
        entity.Property(m => m.SpecificationSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("specification_sha256");
        entity.Property(m => m.ArchitectureSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("architecture_sha256");
        entity.Property(m => m.SourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("source_sha256");
        entity.Property(m => m.CreatedUtc).HasColumnName("created_utc");
        entity.HasIndex(m => new { m.RunId, m.WorkItemId, m.Kind }).IsUnique();
        entity.HasIndex(m => new { m.ProjectId, m.Sequence });
        entity.HasOne<Project>().WithMany().HasForeignKey(m => m.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(m => m.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AtlasLedgerEntryConfiguration : IEntityTypeConfiguration<AtlasLedgerEntry>
{
    public void Configure(EntityTypeBuilder<AtlasLedgerEntry> entity)
    {
        entity.ToTable("atlas_ledger", t => t.HasCheckConstraint("ck_atlas_ledger_sequence", "sequence > 0"));
        entity.HasKey(e => new { e.RunId, e.Sequence });
        entity.Property(e => e.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(e => e.Sequence).ValueGeneratedNever().HasColumnName("sequence");
        entity.Property(e => e.WorkItemId).HasMaxLength(48).HasColumnName("work_item_id");
        entity.Property(e => e.SourceRevision).HasMaxLength(Sha256Hex.Length).HasColumnName("source_revision");
        entity.Property(e => e.ChangesJson).HasColumnName("changes_json");
        entity.Property(e => e.DeltaJson).HasColumnName("delta_json");
        entity.Property(e => e.GraphJson).HasMaxLength(AtlasLedgerEntry.MaxGraphBytes).HasColumnName("graph_json");
        entity.Property(e => e.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(e => e.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EngineeringSourceWriteConfiguration : IEntityTypeConfiguration<EngineeringSourceWrite>
{
    public void Configure(EntityTypeBuilder<EngineeringSourceWrite> entity)
    {
        entity.ToTable("engineering_source_writes");
        entity.HasKey(w => w.Sequence);
        entity.Property(w => w.Sequence).ValueGeneratedOnAdd().HasColumnName("sequence");
        entity.Property(w => w.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(w => w.BeforeSourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("before_source_sha256");
        entity.Property(w => w.AfterSourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("after_source_sha256");
        entity.Property(w => w.LeaseId).HasMaxLength(HexId.Length).HasColumnName("lease_id");
        entity.HasIndex(w => w.LeaseId).IsUnique();
        entity.HasIndex(w => new { w.RunId, w.Sequence });
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(w => w.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EngineeringSourceProvenanceConfiguration : IEntityTypeConfiguration<EngineeringSourceProvenance>
{
    public void Configure(EntityTypeBuilder<EngineeringSourceProvenance> entity)
    {
        entity.ToTable("engineering_source_provenance");
        entity.HasKey(p => p.LeaseId);
        entity.Property(p => p.LeaseId).HasMaxLength(HexId.Length).HasColumnName("lease_id");
        entity.Property(p => p.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(p => p.WorkItemId).HasMaxLength(48).HasColumnName("work_item_id");
        entity.Property(p => p.PlanSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("plan_sha256");
        entity.Property(p => p.BeforeSourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("before_source_sha256");
        entity.Property(p => p.AfterSourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("after_source_sha256");
        entity.Property(p => p.ChangesSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("changes_sha256");
        entity.Property(p => p.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<Domain.Inference.InferenceLease>().WithMany().HasForeignKey(p => p.LeaseId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(p => p.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EngineeringSourceInheritanceConfiguration : IEntityTypeConfiguration<EngineeringSourceInheritance>
{
    public void Configure(EntityTypeBuilder<EngineeringSourceInheritance> entity)
    {
        entity.ToTable("engineering_source_inheritance");
        entity.HasKey(i => i.RunId);
        entity.Property(i => i.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(i => i.ParentRunId).HasMaxLength(HexId.Length).HasColumnName("parent_run_id");
        entity.Property(i => i.SourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("source_sha256");
        entity.Property(i => i.Kind).AsCheckedText(entity, "engineering_source_inheritance", "kind");
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(i => i.RunId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(i => i.ParentRunId).OnDelete(DeleteBehavior.Cascade);
    }
}
