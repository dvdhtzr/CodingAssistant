using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class IssueDispositionConfiguration : IEntityTypeConfiguration<IssueDisposition>
{
    public void Configure(EntityTypeBuilder<IssueDisposition> entity)
    {
        entity.ToTable("issue_dispositions");
        entity.HasKey(d => new { d.ProjectId, d.IssueId, d.Revision });
        entity.Property(d => d.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(d => d.IssueId).HasMaxLength(Sha256Hex.Length).HasColumnName("issue_id");
        entity.Property(d => d.Revision).HasColumnName("revision");
        entity.Property(d => d.Decision).HasMaxLength(16).HasColumnName("decision");
        entity.Property(d => d.Rationale).HasMaxLength(1600).HasColumnName("rationale");
        entity.Property(d => d.OwnerId).HasMaxLength(64).HasColumnName("owner_id");
        entity.Property(d => d.ReferencesSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("references_sha256");
        entity.Property(d => d.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<Project>().WithMany().HasForeignKey(d => d.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
