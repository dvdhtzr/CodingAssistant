using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class ArchitectureDecisionConfiguration : IEntityTypeConfiguration<ArchitectureDecision>
{
    public void Configure(EntityTypeBuilder<ArchitectureDecision> entity)
    {
        entity.ToTable("architecture_decisions", t =>
        {
            t.HasCheckConstraint("ck_architecture_decisions_revision", "revision > 0");
            t.HasCheckConstraint("ck_architecture_decisions_specification_version", "specification_version > 0");
        });
        entity.HasKey(d => new { d.ProjectId, d.Topic, d.Revision });
        entity.Property(d => d.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(d => d.Topic).HasMaxLength(48).HasColumnName("topic");
        entity.Property(d => d.Revision).ValueGeneratedNever().HasColumnName("revision");
        entity.Property(d => d.SpecificationVersion).HasColumnName("specification_version");
        entity.Property(d => d.SpecificationSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("specification_sha256");
        entity.Property(d => d.RecommendedOptionId).HasMaxLength(48).HasColumnName("recommended_option_id");
        entity.Property(d => d.Rationale).HasMaxLength(2000).HasColumnName("rationale");
        entity.Property(d => d.OptionsJson).HasMaxLength(16000).HasColumnName("options_json");
        entity.Property(d => d.ProposalSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("proposal_sha256");

        // Concurrency token: two simultaneous reviews or proposals cannot both change one revision.
        entity.Property(d => d.Status).AsCheckedText(entity, "architecture_decisions", "status").IsConcurrencyToken();
        entity.Property(d => d.SelectedOptionId).HasMaxLength(48).HasColumnName("selected_option_id");
        entity.Property(d => d.ProposedUtc).HasColumnName("proposed_utc");
        entity.Property(d => d.ReviewedUtc).HasColumnName("reviewed_utc");
        entity.Ignore(d => d.Options);
        entity.Ignore(d => d.SelectedOption);
        entity.HasOne<Project>().WithMany().HasForeignKey(d => d.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ImplementationPlanConfiguration : IEntityTypeConfiguration<ImplementationPlan>
{
    public void Configure(EntityTypeBuilder<ImplementationPlan> entity)
    {
        entity.ToTable("implementation_plans", t =>
        {
            t.HasCheckConstraint("ck_implementation_plans_revision", "revision > 0");
            t.HasCheckConstraint("ck_implementation_plans_specification_version", "specification_version > 0");
        });
        entity.HasKey(p => new { p.ProjectId, p.Revision });
        entity.Property(p => p.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(p => p.Revision).ValueGeneratedNever().HasColumnName("revision");
        entity.Property(p => p.SpecificationVersion).HasColumnName("specification_version");
        entity.Property(p => p.SpecificationSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("specification_sha256");
        entity.Property(p => p.ArchitectureSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("architecture_sha256");
        entity.Property(p => p.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(p => p.OutlineJson).HasMaxLength(32000).HasColumnName("outline_json");
        entity.Property(p => p.PlanSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("plan_sha256");

        // Concurrency token: two simultaneous approvals cannot both record a handoff.
        entity.Property(p => p.Status).AsCheckedText(entity, "implementation_plans", "status").IsConcurrencyToken();
        entity.Property(p => p.CreatedUtc).HasColumnName("created_utc");
        entity.Property(p => p.ApprovedUtc).HasColumnName("approved_utc");
        entity.Ignore(p => p.Outline);
        entity.HasOne<Project>().WithMany().HasForeignKey(p => p.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
