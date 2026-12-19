using CodingAssistant.Domain.Capabilities;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class McpCapabilityGrantConfiguration : IEntityTypeConfiguration<McpCapabilityGrant>
{
    public void Configure(EntityTypeBuilder<McpCapabilityGrant> entity)
    {
        entity.ToTable("mcp_capability_grants");
        entity.HasKey(g => new { g.ProjectId, g.GrantId });
        entity.Property(g => g.ApprovalSha256).HasMaxLength(64).HasColumnName("approval_sha256");
        entity.Property(g => g.ApprovedUtc).HasColumnName("approved_utc");
        entity.Property(g => g.ArgumentSha256).HasMaxLength(64).HasColumnName("argument_sha256");
        entity.Property(g => g.ContinuationLeaseId).HasMaxLength(32).HasColumnName("continuation_lease_id");
        entity.Property(g => g.ContinuationSha256).HasMaxLength(64).HasColumnName("continuation_sha256");
        entity.Property(g => g.FinishedUtc).HasColumnName("finished_utc");
        entity.Property(g => g.GrantId).HasMaxLength(32).HasColumnName("grant_id");
        entity.Property(g => g.InvocationId).HasMaxLength(32).HasColumnName("invocation_id");
        entity.Property(g => g.InvocationSha256).HasMaxLength(64).HasColumnName("invocation_sha256");
        entity.Property(g => g.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(g => g.ModelDigest).HasMaxLength(64).HasColumnName("model_digest");
        entity.Property(g => g.Port).HasColumnName("port");
        entity.Property(g => g.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(32).HasColumnName("project_id");
        entity.Property(g => g.ResultSha256).HasMaxLength(64).HasColumnName("result_sha256");
        entity.Property(g => g.Revision).IsConcurrencyToken().HasColumnName("revision");
        entity.Property(g => g.RevokedUtc).HasColumnName("revoked_utc");
        entity.Property(g => g.SelectionLeaseId).HasMaxLength(32).HasColumnName("selection_lease_id");
        entity.Property(g => g.SelectionSha256).HasMaxLength(64).HasColumnName("selection_sha256");
        entity.Property(g => g.State).AsCheckedText(entity, "mcp_capability_grants", "state");
        entity.HasIndex(g => new { g.ProjectId, g.InvocationId }).IsUnique();
        entity.HasOne<Project>().WithMany().HasForeignKey(g => g.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
