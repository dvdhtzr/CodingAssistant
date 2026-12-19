using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class NativeDispatchObligationConfiguration : IEntityTypeConfiguration<NativeDispatchObligation>
{
    public void Configure(EntityTypeBuilder<NativeDispatchObligation> entity)
    {
        entity.ToTable("native_dispatch_obligations", table =>
            table.HasCheckConstraint("ck_native_dispatch_obligations_job", @"job_name = ('Local\CodingAssistant-Pilot-' || attempt_id)"));
        entity.HasKey(o => o.AttemptId);
        entity.Property(o => o.AttemptId).HasMaxLength(HexId.Length).HasColumnName("attempt_id");
        entity.Property(o => o.AdmissionId).HasMaxLength(HexId.Length).HasColumnName("admission_id");
        entity.Property(o => o.ProposalId).HasMaxLength(HexId.Length).HasColumnName("proposal_id");
        entity.Property(o => o.AuthorizationSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("authorization_sha256");
        entity.Property(o => o.ConsentSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("consent_sha256");
        entity.Property(o => o.DescriptorSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("descriptor_sha256");
        entity.Property(o => o.TransportSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("transport_sha256");
        entity.Property(o => o.HistoricalBindingSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("historical_binding_sha256");
        entity.Property(o => o.HistoricalEvidenceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("historical_evidence_sha256");
        entity.Property(o => o.EngineId).HasMaxLength(200).HasColumnName("engine_id");
        entity.Property(o => o.PolicySha256).HasMaxLength(Sha256Hex.Length).HasColumnName("policy_sha256");
        entity.Property(o => o.ImageId).HasMaxLength(71).HasColumnName("image_id");
        entity.Property(o => o.CandidateSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("candidate_sha256");
        entity.Property(o => o.ArchiveSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("archive_sha256");
        entity.Property(o => o.JobName).HasMaxLength(100).HasColumnName("job_name");
        entity.Property(o => o.IdentitySha256).HasMaxLength(Sha256Hex.Length).HasColumnName("identity_sha256");
        entity.Property(o => o.CreatedUtc).HasColumnName("created_utc");
        entity.Property(o => o.UpdatedUtc).HasColumnName("updated_utc");
        entity.Property(o => o.State).AsCheckedText(entity, "native_dispatch_obligations", "state").IsConcurrencyToken();
        entity.Ignore(o => o.ExecutionEnabled);
        entity.Ignore(o => o.CleanupConfirmed);
        entity.HasIndex(o => o.AdmissionId).IsUnique();
        entity.HasIndex(o => o.JobName).IsUnique();
        entity.HasIndex(o => o.IdentitySha256).IsUnique();
        // The attempt exclusion survives deletion of the admission, proposal, run and project.
        entity.HasOne<NativePilotAttempt>().WithMany().HasForeignKey(o => o.AttemptId).OnDelete(DeleteBehavior.Restrict);
    }
}
