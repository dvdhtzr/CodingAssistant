using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Independent optional capture inventory. No bodies, arbitrary text, or FK to
/// an envelope: its metadata may outlive encrypted content, but never its project.</summary>
internal sealed class ObservatoryCaptureMetadataRow
{
    private ObservatoryCaptureMetadataRow()
    {
    }

    internal ObservatoryCaptureMetadataRow(CaptureIdentity identity)
    {
        identity.Validate();
        ProjectId = identity.ProjectId;
        Id = identity.CaptureId;
        InvocationId = identity.InvocationId;
        Round = identity.Round;
        ConsultationOrdinal = identity.ConsultationOrdinal;
        PolicyRevision = identity.PolicyRevision;
        Level = identity.Level;
        Classification = identity.Classification;
        CreatedUtc = identity.CreatedUtc;
        ContentExpiresUtc = identity.ExpiresUtc;
        ExpiresUtc = identity.CreatedUtc.AddDays(CaptureLimits.MetadataDays);
        Redacted = identity.Redacted;
        Truncated = identity.Truncated;
        PlaintextBytes = identity.PlaintextBytes;
    }

    public ProjectId ProjectId { get; private set; }
    public string Id { get; private set; } = "";
    public string InvocationId { get; private set; } = "";
    public int Round { get; private set; }
    public int? ConsultationOrdinal { get; private set; }
    public long PolicyRevision { get; private set; }
    public RecordingLevel Level { get; private set; }
    public CaptureClassification Classification { get; private set; }
    public DateTimeOffset CreatedUtc { get; private set; }
    public DateTimeOffset ContentExpiresUtc { get; private set; }
    public DateTimeOffset ExpiresUtc { get; private set; }
    public bool Redacted { get; private set; }
    public bool Truncated { get; private set; }
    public int PlaintextBytes { get; private set; }
}

internal sealed class ObservatoryCaptureMetadataConfiguration : IEntityTypeConfiguration<ObservatoryCaptureMetadataRow>
{
    public void Configure(EntityTypeBuilder<ObservatoryCaptureMetadataRow> entity)
    {
        const string table = "observatory_capture_metadata";
        entity.ToTable(table, t =>
        {
            t.HasCheckConstraint("ck_observatory_metadata_revision", "policy_revision > 0 AND level <> 'Operational'");
            t.HasCheckConstraint("ck_observatory_metadata_round", "round BETWEEN 1 AND 5");
            t.HasCheckConstraint("ck_observatory_metadata_expiry", "expires_utc > content_expires_utc AND content_expires_utc > created_utc");
            t.HasCheckConstraint("ck_observatory_metadata_size", "plaintext_bytes BETWEEN 1 AND 2097152");
            t.HasCheckConstraint("ck_observatory_metadata_tool",
                "(classification IN ('AtlasArguments','AtlasResult') AND consultation_ordinal IS NOT NULL AND consultation_ordinal BETWEEN 1 AND 2) OR " +
                "(classification NOT IN ('AtlasArguments','AtlasResult') AND consultation_ordinal IS NULL)");
            t.HasCheckConstraint("ck_observatory_metadata_protocol",
                "classification NOT IN ('ProviderRequest','ProviderResponse') OR level = 'FullProtocol'");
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
        entity.Property(c => c.ContentExpiresUtc).HasColumnName("content_expires_utc");
        entity.Property(c => c.ExpiresUtc).HasColumnName("expires_utc");
        entity.Property(c => c.Redacted).HasColumnName("redacted");
        entity.Property(c => c.Truncated).HasColumnName("truncated");
        entity.Property(c => c.PlaintextBytes).HasColumnName("plaintext_bytes");
        entity.HasOne<Project>().WithMany().HasForeignKey(c => c.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(c => c.ExpiresUtc).HasDatabaseName("ix_observatory_metadata_expiry");
        entity.HasIndex(c => new { c.ProjectId, c.InvocationId, c.Round }).HasDatabaseName("ix_observatory_metadata_invocation");
    }
}
