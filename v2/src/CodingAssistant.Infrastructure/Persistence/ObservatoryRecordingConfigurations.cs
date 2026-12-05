using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class ObservatoryPolicyConfiguration : IEntityTypeConfiguration<ObservatoryPolicyRow>
{
    public void Configure(EntityTypeBuilder<ObservatoryPolicyRow> entity)
    {
        const string table = "observatory_recording_policies";
        entity.ToTable(table, t => t.HasCheckConstraint("ck_observatory_policy_revision",
            "revision > 0"));
        entity.HasKey(p => p.ProjectId);
        entity.Property(p => p.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(p => p.Revision).IsConcurrencyToken().HasColumnName("revision");
        entity.Property(p => p.Level).AsCheckedText(entity, table, "level");
        entity.HasOne<Project>().WithMany().HasForeignKey(p => p.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ObservatoryCaptureConfiguration : IEntityTypeConfiguration<ObservatoryCaptureRow>
{
    public void Configure(EntityTypeBuilder<ObservatoryCaptureRow> entity)
    {
        const string table = "observatory_protected_captures";
        entity.ToTable(table, t =>
        {
            t.HasCheckConstraint("ck_observatory_capture_schema", "schema_version = 1");
            t.HasCheckConstraint("ck_observatory_capture_revision", "policy_revision > 0 AND level <> 'Operational'");
            t.HasCheckConstraint("ck_observatory_capture_round", "round BETWEEN 1 AND 5");
            t.HasCheckConstraint("ck_observatory_capture_tool",
                "(classification IN ('AtlasArguments','AtlasResult') AND consultation_ordinal IS NOT NULL AND consultation_ordinal BETWEEN 1 AND 2) OR " +
                "(classification NOT IN ('AtlasArguments','AtlasResult') AND consultation_ordinal IS NULL)");
            t.HasCheckConstraint("ck_observatory_capture_protocol",
                "classification NOT IN ('ProviderRequest','ProviderResponse') OR level = 'FullProtocol'");
            t.HasCheckConstraint("ck_observatory_capture_envelope",
                "plaintext_bytes BETWEEN 1 AND 2097152 AND length(ciphertext) = plaintext_bytes AND length(nonce) = 12 AND length(tag) = 16");
            t.HasCheckConstraint("ck_observatory_capture_expiry", "expires_utc > created_utc");
        });
        entity.HasKey(c => new { c.ProjectId, c.Id });
        entity.Property(c => c.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(c => c.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(c => c.InvocationId).HasMaxLength(HexId.Length).HasColumnName("invocation_id");
        entity.Property(c => c.Round).HasColumnName("round");
        entity.Property(c => c.ConsultationOrdinal).HasColumnName("consultation_ordinal");
        entity.Property(c => c.PolicyRevision).HasColumnName("policy_revision");
        entity.Property(c => c.Level).AsCheckedText(entity, table, "level");
        entity.Property(c => c.Classification).AsCheckedText(entity, table, "classification");
        entity.Property(c => c.CreatedUtc).HasColumnName("created_utc");
        entity.Property(c => c.ExpiresUtc).HasColumnName("expires_utc");
        entity.Property(c => c.Redacted).HasColumnName("redacted");
        entity.Property(c => c.Truncated).HasColumnName("truncated");
        entity.Property(c => c.PlaintextBytes).HasColumnName("plaintext_bytes");
        entity.Property(c => c.SchemaVersion).HasColumnName("schema_version");
        entity.Property(c => c.Nonce).HasColumnName("nonce");
        entity.Property(c => c.Ciphertext).HasColumnName("ciphertext");
        entity.Property(c => c.Tag).HasColumnName("tag");
        entity.HasOne<Project>().WithMany().HasForeignKey(c => c.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(c => new { c.ProjectId, c.InvocationId, c.Round }).HasDatabaseName("ix_observatory_capture_invocation");
        entity.HasIndex(c => c.ExpiresUtc).HasDatabaseName("ix_observatory_capture_expiry");
        entity.HasIndex(c => c.Nonce).IsUnique().HasDatabaseName("ux_observatory_capture_nonce");
    }
}
