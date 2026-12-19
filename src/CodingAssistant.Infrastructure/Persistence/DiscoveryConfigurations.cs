using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Domain.Skills;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class InterviewSessionConfiguration : IEntityTypeConfiguration<InterviewSession>
{
    public void Configure(EntityTypeBuilder<InterviewSession> entity)
    {
        entity.ToTable("interview_sessions");
        entity.HasKey(s => s.ProjectId);
        entity.Property(s => s.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(s => s.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(s => s.ReadyForSpecification).HasColumnName("ready_for_specification");
        entity.HasOne<Project>().WithMany().HasForeignKey(s => s.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class InterviewMessageConfiguration : IEntityTypeConfiguration<InterviewMessage>
{
    public void Configure(EntityTypeBuilder<InterviewMessage> entity)
    {
        entity.ToTable("interview_messages", t => t.HasCheckConstraint("ck_interview_messages_sequence", "sequence > 0"));
        entity.HasKey(m => new { m.ProjectId, m.Sequence });
        entity.Property(m => m.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(m => m.Sequence).ValueGeneratedNever().HasColumnName("sequence");
        entity.Property(m => m.Speaker).AsCheckedText(entity, "interview_messages", "speaker");
        entity.Property(m => m.Content).HasMaxLength(3000).HasColumnName("content");
        entity.Property(m => m.ChoiceKind).AsCheckedText(entity, "interview_messages", "choice_kind");
        entity.Property(m => m.ChoiceOptionsJson).HasMaxLength(1000).HasColumnName("choice_options_json");
        entity.Property(m => m.CreatedUtc).HasColumnName("created_utc");
        entity.Ignore(m => m.Choice);
        entity.HasOne<Project>().WithMany().HasForeignKey(m => m.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SpecificationConfiguration : IEntityTypeConfiguration<Specification>
{
    public void Configure(EntityTypeBuilder<Specification> entity)
    {
        entity.ToTable("specifications", t => t.HasCheckConstraint("ck_specifications_version", "version > 0"));
        entity.HasKey(s => new { s.ProjectId, s.Version });
        entity.Property(s => s.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(s => s.Version).ValueGeneratedNever().HasColumnName("version");
        entity.Property(s => s.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(s => s.Content).HasMaxLength(16000).HasColumnName("content");
        entity.Property(s => s.Sha256).HasMaxLength(Sha256Hex.Length).HasColumnName("sha256");

        // Concurrency token: two simultaneous approvals cannot both record a handoff.
        entity.Property(s => s.Status).AsCheckedText(entity, "specifications", "status").IsConcurrencyToken();
        entity.Property(s => s.CreatedUtc).HasColumnName("created_utc");
        entity.Property(s => s.ApprovedUtc).HasColumnName("approved_utc");
        entity.Ignore(s => s.IsActive);
        entity.HasOne<Project>().WithMany().HasForeignKey(s => s.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SkillReviewConfiguration : IEntityTypeConfiguration<SkillReviewEvent>
{
    public void Configure(EntityTypeBuilder<SkillReviewEvent> entity)
    {
        entity.ToTable("skill_reviews", t => t.HasCheckConstraint("ck_skill_reviews_revision",
            $"revision BETWEEN 1 AND {SkillReviewEvent.MaxRevisions}"));
        entity.HasKey(r => new { r.ProjectId, r.SkillName, r.Revision });
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(r => r.SkillName).HasMaxLength(64).HasColumnName("skill_name");
        entity.Property(r => r.Revision).ValueGeneratedNever().HasColumnName("revision");
        entity.Property(r => r.Role).AsCheckedText(entity, "skill_reviews", "role");
        entity.Property(r => r.Version).HasMaxLength(20).HasColumnName("version");
        entity.Property(r => r.ContentSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("content_sha256");
        entity.Property(r => r.License).HasMaxLength(100).HasColumnName("license");
        entity.Property(r => r.ReviewSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("review_sha256");
        entity.Property(r => r.Decision).AsCheckedText(entity, "skill_reviews", "decision");
        entity.Property(r => r.LocalUseConfirmed).HasColumnName("local_use_confirmed");
        entity.Property(r => r.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SkillUseConfiguration : IEntityTypeConfiguration<SkillUse>
{
    public void Configure(EntityTypeBuilder<SkillUse> entity)
    {
        entity.ToTable("skill_uses");
        entity.HasKey(u => new { u.ProjectId, u.RequestId });
        entity.Property(u => u.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(u => u.RequestId).HasMaxLength(HexId.Length).HasColumnName("request_id");
        entity.Property(u => u.SkillName).HasMaxLength(64).HasColumnName("skill_name");
        entity.Property(u => u.Role).AsCheckedText(entity, "skill_uses", "role");
        entity.Property(u => u.ReviewRevision).HasColumnName("review_revision");
        entity.Property(u => u.ReviewSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("review_sha256");
        entity.Property(u => u.ContentSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("content_sha256");
        entity.Property(u => u.Operation).HasMaxLength(60).HasColumnName("operation");
        entity.Property(u => u.ContextSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("context_sha256");
        entity.Property(u => u.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(u => u.Status).AsCheckedText(entity, "skill_uses", "status");
        entity.Property(u => u.CreatedUtc).HasColumnName("created_utc");
        entity.Property(u => u.FinishedUtc).HasColumnName("finished_utc");
        entity.HasOne<Project>().WithMany().HasForeignKey(u => u.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
