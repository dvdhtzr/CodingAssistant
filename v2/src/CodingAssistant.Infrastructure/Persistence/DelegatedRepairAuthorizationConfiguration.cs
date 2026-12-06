using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class DelegatedRepairAuthorizationConfiguration : IEntityTypeConfiguration<DelegatedRepairAuthorization>
{
    public void Configure(EntityTypeBuilder<DelegatedRepairAuthorization> entity)
    {
        entity.ToTable("delegated_repair_authorizations", t =>
        {
            t.HasCheckConstraint("ck_delegated_repair_revision", "revision >= 1 AND revision <= 3 AND session_revision >= 1");
            t.HasCheckConstraint("ck_delegated_repair_binding", "length(binding_json) <= 8192");
            t.HasCheckConstraint("ck_delegated_repair_consumption",
                "(consumed_job_id IS NULL AND consumed_utc IS NULL AND admission_sha256 IS NULL) OR " +
                "(consumed_job_id IS NOT NULL AND consumed_utc IS NOT NULL AND admission_sha256 IS NOT NULL)");
        });
        entity.HasKey(r => r.Id);
        entity.Property(r => r.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(r => r.SessionId).HasMaxLength(HexId.Length).HasColumnName("session_id");
        entity.Property(r => r.SessionRevision).HasColumnName("session_revision");
        entity.Property(r => r.BindingJson).HasMaxLength(8192).HasColumnName("binding_json");
        entity.Property(r => r.BindingSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("binding_sha256");
        entity.Property(r => r.Revision).HasColumnName("revision").IsConcurrencyToken();
        entity.Property(r => r.ConsumedJobId).HasMaxLength(HexId.Length).HasColumnName("consumed_job_id");
        entity.Property(r => r.AdmissionSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("admission_sha256");
        entity.Property(r => r.ApprovedUtc).HasColumnName("approved_utc");
        entity.Property(r => r.ConsumedUtc).HasColumnName("consumed_utc");
        entity.Property(r => r.RevokedUtc).HasColumnName("revoked_utc");
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<CollaborationSession>().WithMany().HasForeignKey(r => r.SessionId).OnDelete(DeleteBehavior.Cascade);
        // One grant per exact session epoch, even when revoked or consumed. No budget reset by replacement.
        entity.HasIndex(r => new { r.SessionId, r.SessionRevision }).IsUnique();
        entity.HasIndex(r => r.ConsumedJobId).IsUnique();
        entity.HasIndex(r => new { r.ProjectId, r.SessionId, r.ApprovedUtc });
    }
}
