using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> entity)
    {
        entity.ToTable("projects");
        entity.HasKey(p => p.Id);
        entity.Property(p => p.Id).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(p => p.Title).HasMaxLength(Project.MaxTitleLength).HasColumnName("title");
        entity.Property(p => p.Objective).HasMaxLength(Project.MaxObjectiveLength).HasColumnName("objective");
        entity.Property(p => p.CreatedUtc).HasColumnName("created_utc");
        entity.Property(p => p.Revision).IsConcurrencyToken().HasColumnName("revision");
    }
}

internal sealed class JobConfiguration : IEntityTypeConfiguration<Job>
{
    public void Configure(EntityTypeBuilder<Job> entity)
    {
        entity.ToTable("jobs");
        entity.HasKey(j => j.Id);
        entity.Property(j => j.Id).HasConversion(Conversions.JobId).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(j => j.Kind).HasMaxLength(100).HasColumnName("kind");
        entity.Property(j => j.ProjectId).HasConversion(Conversions.ProjectId!).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(j => j.PayloadJson).HasColumnName("payload_json");
        entity.Property(j => j.BindingSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("binding_sha256");
        entity.Property(j => j.State).AsCheckedText(entity, "jobs", "state");
        entity.Property(j => j.Attempt).HasColumnName("attempt");
        entity.Property(j => j.MaxAttempts).HasColumnName("max_attempts");
        entity.Property(j => j.ErrorCode).HasMaxLength(60).HasColumnName("error_code");
        entity.Property(j => j.CreatedUtc).HasColumnName("created_utc");
        entity.Property(j => j.UpdatedUtc).HasColumnName("updated_utc");
        entity.Ignore(j => j.IsTerminal);
        entity.HasOne<Project>().WithMany().HasForeignKey(j => j.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(j => new { j.State, j.CreatedUtc }).HasDatabaseName("ix_jobs_state_created");
    }
}

internal sealed class ActivityEventConfiguration : IEntityTypeConfiguration<ActivityEvent>
{
    public void Configure(EntityTypeBuilder<ActivityEvent> entity)
    {
        entity.ToTable("activity_events");
        entity.HasKey(e => e.Sequence);
        entity.Property(e => e.Sequence).ValueGeneratedOnAdd().HasColumnName("sequence");
        entity.Property(e => e.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(e => e.Kind).HasMaxLength(100).HasColumnName("kind");
        entity.Property(e => e.PayloadJson).HasMaxLength(ActivityEvent.MaxPayloadLength).HasColumnName("payload_json");
        entity.Property(e => e.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(e => new { e.ProjectId, e.Sequence }).HasDatabaseName("ix_activity_project_sequence");
    }
}
