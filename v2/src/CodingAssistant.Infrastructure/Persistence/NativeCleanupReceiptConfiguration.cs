using CodingAssistant.Domain.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class NativeCleanupReceiptConfiguration : IEntityTypeConfiguration<NativeCleanupReceipt>
{
    public void Configure(EntityTypeBuilder<NativeCleanupReceipt> entity)
    {
        entity.ToTable("native_cleanup_receipts");
        entity.HasKey(r => r.AttemptId);
        entity.Property(r => r.AttemptId).HasMaxLength(32).HasColumnName("attempt_id");
        entity.Property(r => r.IdentitySha256).HasMaxLength(64).HasColumnName("identity_sha256");
        entity.Property(r => r.RequestSha256).HasMaxLength(64).HasColumnName("request_sha256");
        entity.Property(r => r.ObserverBindingSha256).HasMaxLength(64).HasColumnName("observer_binding_sha256");
        entity.Property(r => r.ContainerId).HasMaxLength(64).HasColumnName("container_id");
        entity.Property(r => r.JournalSha256).HasMaxLength(64).HasColumnName("journal_sha256");
        entity.Property(r => r.ObservationSha256).HasMaxLength(64).HasColumnName("observation_sha256");
        entity.Property(r => r.ResponseJson).HasMaxLength(4096).HasColumnName("response_json");
        entity.Property(r => r.ReceiptSha256).HasMaxLength(64).HasColumnName("receipt_sha256");
        entity.Property(r => r.RecordedUtc).HasColumnName("recorded_utc");
        entity.HasIndex(r => r.ReceiptSha256).IsUnique();
        entity.HasOne<NativeDispatchObligation>().WithMany().HasForeignKey(r => r.AttemptId).OnDelete(DeleteBehavior.Restrict);
    }
}
