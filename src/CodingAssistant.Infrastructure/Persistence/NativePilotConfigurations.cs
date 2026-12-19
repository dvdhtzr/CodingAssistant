using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class NativePilotAttemptConfiguration : IEntityTypeConfiguration<NativePilotAttempt>
{
    public void Configure(EntityTypeBuilder<NativePilotAttempt> entity)
    {
        entity.ToTable("native_pilot_attempts", table =>
        {
            table.HasCheckConstraint("ck_native_pilot_attempts_flags", "historical IN (0,1) AND cleanup_pending IN (0,1)");
            table.HasCheckConstraint("ck_native_pilot_attempts_historical", "historical = 0 OR cleanup_pending = 0");
        });
        entity.HasKey(a => a.AttemptId);
        entity.Property(a => a.AttemptId).HasMaxLength(HexId.Length).HasColumnName("attempt_id");
        entity.Property(a => a.Historical).HasColumnName("historical");
        entity.Property(a => a.CleanupPending).HasColumnName("cleanup_pending").IsConcurrencyToken();
    }
}

internal sealed class NativePilotAdmissionConfiguration : IEntityTypeConfiguration<NativePilotAdmission>
{
    public void Configure(EntityTypeBuilder<NativePilotAdmission> entity)
    {
        entity.ToTable("native_pilot_admissions", table =>
            table.HasCheckConstraint("ck_native_pilot_admissions_transport_json", "length(transport_json) BETWEEN 2 AND 16000"));
        entity.HasKey(a => a.Id);
        entity.Property(a => a.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(a => a.ProposalId).HasMaxLength(HexId.Length).HasColumnName("proposal_id");
        entity.Property(a => a.RequestId).HasMaxLength(HexId.Length).HasColumnName("request_id");
        entity.Property(a => a.AttemptId).HasMaxLength(HexId.Length).HasColumnName("attempt_id");
        entity.Property(a => a.ConsentSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("consent_sha256");
        entity.Property(a => a.DescriptorSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("descriptor_sha256");
        entity.Property(a => a.TransportSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("transport_sha256");
        entity.Property(a => a.TransportJson).HasMaxLength(16000).HasColumnName("transport_json");
        entity.Property(a => a.HistoricalBindingSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("historical_binding_sha256");
        entity.Property(a => a.HistoricalEvidenceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("historical_evidence_sha256");
        entity.Property(a => a.State).AsCheckedText(entity, "native_pilot_admissions", "state").IsConcurrencyToken();
        entity.Property(a => a.CreatedUtc).HasColumnName("created_utc");
        entity.Property(a => a.UpdatedUtc).HasColumnName("updated_utc");
        entity.Ignore(a => a.ExecutionEnabled);
        entity.Ignore(a => a.RuntimeQualified);
        entity.HasIndex(a => a.ProposalId).IsUnique();
        entity.HasIndex(a => a.RequestId).IsUnique();
        entity.HasIndex(a => a.AttemptId).IsUnique();
        entity.HasIndex(a => a.ConsentSha256).IsUnique();
        entity.HasOne<NativeExecutionProposal>().WithMany().HasForeignKey(a => a.ProposalId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<NativePilotAttempt>().WithMany().HasForeignKey(a => a.AttemptId).OnDelete(DeleteBehavior.Restrict);
    }
}
