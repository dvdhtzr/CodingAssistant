using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class CoordinationGrantConfiguration : IEntityTypeConfiguration<CoordinationGrant>
{
    public void Configure(EntityTypeBuilder<CoordinationGrant> entity)
    {
        entity.ToTable("coordination_grants", t =>
        {
            t.HasCheckConstraint("ck_coordination_grants_revision", "revision >= 1");
            t.HasCheckConstraint("ck_coordination_grants_row_version", "row_version >= 1");
            t.HasCheckConstraint("ck_coordination_grants_binding_json_size", "length(binding_json) BETWEEN 2 AND 16384");
            t.HasCheckConstraint("ck_coordination_grants_lifecycle", "(state IN ('Proposed','Approved') AND finished_utc IS NULL AND stop_reason IS NULL) OR (state NOT IN ('Proposed','Approved') AND finished_utc IS NOT NULL AND stop_reason IS NOT NULL)");
            t.HasCheckConstraint("ck_coordination_grants_approval", "state NOT IN ('Approved','Completed') OR approved_utc IS NOT NULL");
            t.HasCheckConstraint("ck_coordination_grants_expiry", "expires_utc > created_utc");
        });
        entity.HasKey(r => new { r.ProjectId, r.Id });
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(32).HasColumnName("project_id");
        entity.Property(r => r.Id).HasMaxLength(32).HasColumnName("id");
        entity.Property(r => r.BindingJson).HasMaxLength(16384).HasColumnName("binding_json");
        entity.Property(r => r.BindingSha256).HasMaxLength(64).HasColumnName("binding_sha256");
        entity.Property(r => r.RowVersion).IsConcurrencyToken().HasColumnName("row_version");
        entity.Property(r => r.CreatedUtc).HasColumnName("created_utc");
        entity.Property(r => r.FinishedUtc).HasColumnName("finished_utc");
        entity.Property(r => r.StopReason).AsCheckedText(entity, "coordination_grants", "stop_reason");
        entity.Property(r => r.Phase).AsCheckedText(entity, "coordination_grants", "phase");
        entity.Property(r => r.Revision).HasColumnName("revision");
        entity.Property(r => r.State).AsCheckedText(entity, "coordination_grants", "state");
        entity.Property(r => r.ExpiresUtc).HasColumnName("expires_utc");
        entity.Property(r => r.ApprovedUtc).HasColumnName("approved_utc");
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(r => new { r.ProjectId, r.Phase, r.Revision }).IsUnique();
        entity.HasIndex(r => new { r.ProjectId, r.Phase }).IsUnique().HasDatabaseName("ux_coordination_grants_active").HasFilter("state IN ('Proposed','Approved')");
    }
}

internal sealed class CoordinationIntentConfiguration : IEntityTypeConfiguration<CoordinationIntent>
{
    public void Configure(EntityTypeBuilder<CoordinationIntent> entity)
    {
        entity.ToTable("coordination_intents", t =>
        {
            t.HasCheckConstraint("ck_coordination_intents_row_version", "row_version >= 1");
            t.HasCheckConstraint("ck_coordination_intents_binding_json_size", "length(binding_json) BETWEEN 2 AND 16384");
            t.HasCheckConstraint("ck_coordination_intents_outcome", "(state = 'Reserved' AND finished_utc IS NULL AND result_sha256 IS NULL AND stop_reason IS NULL) OR (state = 'Succeeded' AND finished_utc IS NOT NULL AND result_sha256 IS NOT NULL AND stop_reason IS NULL) OR (state IN ('Failed','Interrupted','Cancelled') AND finished_utc IS NOT NULL AND result_sha256 IS NULL AND stop_reason IS NOT NULL)");
        });
        entity.HasKey(r => new { r.ProjectId, r.Id });
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(32).HasColumnName("project_id");
        entity.Property(r => r.Id).HasMaxLength(32).HasColumnName("id");
        entity.Property(r => r.BindingJson).HasMaxLength(16384).HasColumnName("binding_json");
        entity.Property(r => r.BindingSha256).HasMaxLength(64).HasColumnName("binding_sha256");
        entity.Property(r => r.RowVersion).IsConcurrencyToken().HasColumnName("row_version");
        entity.Property(r => r.CreatedUtc).HasColumnName("created_utc");
        entity.Property(r => r.FinishedUtc).HasColumnName("finished_utc");
        entity.Property(r => r.StopReason).AsCheckedText(entity, "coordination_intents", "stop_reason");
        entity.Property(r => r.GrantId).HasMaxLength(32).HasColumnName("grant_id");
        entity.Property(r => r.JobId).HasMaxLength(32).HasColumnName("job_id");
        entity.Property(r => r.Operation).AsCheckedText(entity, "coordination_intents", "operation");
        entity.Property(r => r.PredecessorSha256).HasMaxLength(64).HasColumnName("predecessor_sha256");
        entity.Property(r => r.State).AsCheckedText(entity, "coordination_intents", "state");
        entity.Property(r => r.ResultSha256).HasMaxLength(64).HasColumnName("result_sha256");
        entity.HasOne<CoordinationGrant>().WithMany().HasForeignKey(r => new { r.ProjectId, r.GrantId }).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(r => r.JobId).IsUnique();
        entity.HasIndex(r => new { r.ProjectId, r.GrantId, r.Operation }).IsUnique();
        entity.HasIndex(r => new { r.ProjectId, r.GrantId, r.Operation, r.PredecessorSha256 }).IsUnique();
        entity.HasIndex(r => new { r.ProjectId, r.GrantId }).IsUnique().HasDatabaseName("ux_coordination_intents_reserved").HasFilter("state = 'Reserved'");
    }
}
