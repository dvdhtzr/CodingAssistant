using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class CollaborationSessionConfiguration : IEntityTypeConfiguration<CollaborationSession>
{
    public void Configure(EntityTypeBuilder<CollaborationSession> entity)
    {
        entity.ToTable("collaboration_sessions", t =>
        {
            t.HasCheckConstraint("ck_collaboration_sessions_revision", "revision >= 1");
            t.HasCheckConstraint("ck_collaboration_sessions_policy_revision", "policy_revision >= 1");
        });
        entity.HasKey(r => r.Id);
        entity.Property(r => r.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(r => r.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(r => r.PlanSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("plan_sha256");
        entity.Property(r => r.SourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("source_sha256");
        entity.Property(r => r.LineageSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("lineage_sha256");
        entity.Property(r => r.PolicyRevision).HasColumnName("policy_revision");
        entity.Property(r => r.PolicySha256).HasMaxLength(Sha256Hex.Length).HasColumnName("policy_sha256");
        entity.Property(r => r.BindingSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("binding_sha256");
        entity.Property(r => r.Revision).HasColumnName("revision").IsConcurrencyToken();
        entity.Property(r => r.State).AsCheckedText(entity, "collaboration_sessions", "state");
        entity.Property(r => r.CreatedUtc).HasColumnName("created_utc");
        entity.Property(r => r.UpdatedUtc).HasColumnName("updated_utc");
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(r => r.RunId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(r => r.ProjectId).IsUnique().HasFilter("state = 'AwaitingDecision'")
            .HasDatabaseName("ux_collaboration_sessions_active");
        entity.HasIndex(r => new { r.ProjectId, r.CreatedUtc });
    }
}

internal sealed class CommunicationRowConfiguration : IEntityTypeConfiguration<CommunicationRow>
{
    public void Configure(EntityTypeBuilder<CommunicationRow> entity)
    {
        entity.ToTable("agent_communications", t =>
        {
            t.HasCheckConstraint("ck_agent_communications_depth", "depth >= 0 AND depth <= 8");
            t.HasCheckConstraint("ck_agent_communications_revision", "session_revision >= 1");
            t.HasCheckConstraint("ck_agent_communications_assignment", "assignment_sequence >= 1");
            t.HasCheckConstraint("ck_agent_communications_proposal_size", "length(proposal_json) <= 16384");
        });
        entity.HasKey(r => r.Sequence);
        entity.Property(r => r.Sequence).ValueGeneratedOnAdd().HasColumnName("sequence");
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(r => r.MessageId).HasMaxLength(HexId.Length).HasColumnName("message_id");
        entity.Property(r => r.SessionId).HasMaxLength(HexId.Length).HasColumnName("session_id");
        entity.Property(r => r.SessionRevision).HasColumnName("session_revision");
        entity.Property(r => r.LeaseId).HasMaxLength(HexId.Length).HasColumnName("lease_id");
        entity.Property(r => r.AssignmentSequence).HasColumnName("assignment_sequence");
        entity.Property(r => r.SourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("source_sha256");
        entity.Property(r => r.From).AsCheckedText(entity, "agent_communications", "from_agent");
        entity.Property(r => r.To).AsCheckedText(entity, "agent_communications", "to_agent");
        entity.Property(r => r.Depth).HasColumnName("depth");
        entity.Property(r => r.ProposalJson).HasMaxLength(16384).HasColumnName("proposal_json");
        entity.Property(r => r.ProposalSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("proposal_sha256");
        entity.Property(r => r.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<CollaborationSession>().WithMany().HasForeignKey(r => r.SessionId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(r => new { r.ProjectId, r.MessageId }).IsUnique();
        entity.HasIndex(r => r.LeaseId).IsUnique();
        entity.HasIndex(r => new { r.ProjectId, r.Sequence });
        entity.HasIndex(r => new { r.ProjectId, r.AssignmentSequence, r.SourceSha256 });
    }
}
