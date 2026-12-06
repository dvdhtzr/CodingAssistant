using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class LineageRepairAuthorizationConfiguration : IEntityTypeConfiguration<LineageRepairAuthorization>
{
    public void Configure(EntityTypeBuilder<LineageRepairAuthorization> entity)
    {
        entity.ToTable("lineage_repair_authorizations", table =>
        {
            table.HasCheckConstraint("ck_lineage_repair_revision", "revision >= 1 AND revision <= 10 AND root_session_revision >= 1");
            table.HasCheckConstraint("ck_lineage_repair_size", "length(approval_json) <= 65536 AND length(admissions_json) <= 8192");
        });
        entity.HasKey(r => r.Id);
        entity.Property(r => r.Id).HasColumnName("id").HasMaxLength(HexId.Length);
        entity.Property(r => r.ProjectId).HasColumnName("project_id").HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length);
        entity.Property(r => r.RootSessionId).HasColumnName("root_session_id").HasMaxLength(HexId.Length);
        entity.Property(r => r.RootSessionRevision).HasColumnName("root_session_revision");
        entity.Property(r => r.ApprovalJson).HasColumnName("approval_json").HasMaxLength(65536);
        entity.Property(r => r.ApprovalSha256).HasColumnName("approval_sha256").HasMaxLength(Sha256Hex.Length);
        entity.Property(r => r.AdmissionsJson).HasColumnName("admissions_json").HasMaxLength(8192);
        entity.Property(r => r.AdmissionsSha256).HasColumnName("admissions_sha256").HasMaxLength(Sha256Hex.Length);
        entity.Property(r => r.Revision).HasColumnName("revision").IsConcurrencyToken();
        entity.Property(r => r.ApprovedUtc).HasColumnName("approved_utc");
        entity.Property(r => r.RevokedUtc).HasColumnName("revoked_utc");
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<CollaborationSession>().WithMany().HasForeignKey(r => r.RootSessionId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(r => new { r.RootSessionId, r.RootSessionRevision }).IsUnique();
        entity.HasIndex(r => new { r.ProjectId, r.ApprovedUtc });
    }
}
