using CodingAssistant.Domain.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class NativeMissingJournalDispositionConfiguration : IEntityTypeConfiguration<NativeMissingJournalDisposition>
{
    public void Configure(EntityTypeBuilder<NativeMissingJournalDisposition> entity)
    {
        entity.ToTable("native_missing_journal_dispositions");
        entity.HasKey(r => r.AttemptId);
        entity.Property(r => r.AttemptId).HasMaxLength(32).HasColumnName("attempt_id");
        entity.Property(r => r.BindingJson).HasMaxLength(16384).HasColumnName("binding_json");
        entity.Property(r => r.ObservationJson).HasMaxLength(4096).HasColumnName("observation_json");
        entity.Property(r => r.ObserverBindingSha256).HasMaxLength(64).HasColumnName("observer_binding_sha256");
        entity.Property(r => r.PlanSha256).HasMaxLength(64).HasColumnName("plan_sha256");
        entity.Property(r => r.ConfirmationSha256).HasMaxLength(64).HasColumnName("confirmation_sha256");
        entity.Property(r => r.ReceiptSha256).HasMaxLength(64).HasColumnName("receipt_sha256");
        entity.Property(r => r.RecordedUtc).HasColumnName("recorded_utc");
        entity.HasIndex(r => r.ReceiptSha256).IsUnique();
        entity.HasOne<NativeDispatchObligation>().WithMany().HasForeignKey(r => r.AttemptId).OnDelete(DeleteBehavior.Restrict);
    }
}
