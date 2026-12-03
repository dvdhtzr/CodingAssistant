using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class WorkPlanRevisionConfiguration : IEntityTypeConfiguration<WorkPlanRevisionRow>
{
    public void Configure(EntityTypeBuilder<WorkPlanRevisionRow> entity)
    {
        entity.ToTable("work_plan_revisions", t => t.HasCheckConstraint("ck_work_plan_revisions_revision", "revision >= 1"));
        entity.HasKey(r => new { r.ProjectId, r.PlanSha256, r.Revision });
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(r => r.PlanSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("plan_sha256");
        entity.Property(r => r.Revision).ValueGeneratedNever().HasColumnName("revision");
        entity.Property(r => r.PackagesJson).HasColumnName("packages_json");
        entity.Property(r => r.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
