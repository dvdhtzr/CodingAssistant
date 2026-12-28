using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class KnowledgeEvaluationReportConfiguration : IEntityTypeConfiguration<KnowledgeEvaluationReportRow>
{
    public void Configure(EntityTypeBuilder<KnowledgeEvaluationReportRow> entity)
    {
        entity.ToTable("knowledge_evaluation_reports");
        entity.HasKey(row => row.ReportId);
        entity.Property(row => row.ReportId).HasMaxLength(HexId.Length).HasColumnName("report_id");
        entity.Property(row => row.CorpusId).HasMaxLength(80).HasColumnName("corpus_id");
        entity.Property(row => row.CorpusRevision).HasColumnName("corpus_revision");
        entity.Property(row => row.CorpusSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("corpus_sha256");
        entity.Property(row => row.ReportSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("report_sha256");
        entity.Property(row => row.ScoresJson).HasColumnName("scores_json");
        entity.Property(row => row.RecordedUtc).HasColumnName("recorded_utc");
        entity.HasIndex(row => new { row.CorpusId, row.CorpusRevision }).HasDatabaseName("ix_knowledge_evaluation_corpus");
    }
}

internal sealed class KnowledgeEvaluationPairPlanConfiguration : IEntityTypeConfiguration<KnowledgeEvaluationPairPlanRow>
{
    public void Configure(EntityTypeBuilder<KnowledgeEvaluationPairPlanRow> entity)
    {
        entity.ToTable("knowledge_evaluation_pair_plans");
        entity.HasKey(row => row.PlanId);
        entity.Property(row => row.PlanId).HasMaxLength(HexId.Length).HasColumnName("plan_id");
        entity.Property(row => row.CorpusSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("corpus_sha256");
        entity.Property(row => row.CorpusRevision).HasColumnName("corpus_revision");
        entity.Property(row => row.ModelDigest).HasMaxLength(Sha256Hex.Length).HasColumnName("model_digest");
        entity.Property(row => row.Task).HasMaxLength(500).HasColumnName("task");
        entity.Property(row => row.CharacterBudget).HasColumnName("character_budget");
        entity.Property(row => row.CaseIdsJson).HasColumnName("case_ids_json");
        entity.Property(row => row.PlanSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("plan_sha256");
        entity.Property(row => row.State).HasMaxLength(20).HasColumnName("state");
        entity.Property(row => row.ApprovedUtc).HasColumnName("approved_utc");
        entity.HasIndex(row => row.PlanSha256).IsUnique().HasDatabaseName("ux_knowledge_pair_plan_sha256");
    }
}

internal sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> entity)
    {
        entity.ToTable("projects");
        entity.HasKey(p => p.Id);
        entity.Property(p => p.Id).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(p => p.RequestId).HasMaxLength(HexId.Length).HasColumnName("request_id");
        entity.HasIndex(p => p.RequestId).IsUnique().HasDatabaseName("ux_projects_request_id");
        entity.Property(p => p.Title).HasMaxLength(Project.MaxTitleLength).HasColumnName("title");
        entity.Property(p => p.Objective).HasMaxLength(Project.MaxObjectiveLength).HasColumnName("objective");
        entity.Property(p => p.CreatedUtc).HasColumnName("created_utc");
        entity.Property(p => p.Revision).IsConcurrencyToken().HasColumnName("revision");
        entity.OwnsOne(p => p.LanguageTarget, target =>
        {
            target.Property(x => x.Language).HasConversion<string>().HasColumnName("language");
            target.Property(x => x.LanguageVersion).HasColumnName("language_version");
            target.Property(x => x.RuntimeFamily).HasColumnName("runtime_family");
            target.Property(x => x.Stability).HasConversion<string>().HasColumnName("stability");
        });
        entity.Property(p => p.LanguageTargetDigest).HasMaxLength(Sha256Hex.Length).HasColumnName("language_target_digest");
        entity.OwnsOne(p => p.FrameworkTarget, target =>
        {
            target.Property(x => x.Framework).HasConversion<string>().IsRequired().HasColumnName("framework");
            target.Property(x => x.FrameworkVersion).IsRequired().HasColumnName("framework_version");
        });
        entity.Property(p => p.FrameworkTargetDigest).HasMaxLength(Sha256Hex.Length).HasColumnName("framework_target_digest");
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
        entity.Property(j => j.NextStep).AsCheckedText(entity, "jobs", "next_step");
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
        entity.Property(e => e.Category).AsCheckedText(entity, "activity_events", "category");
        entity.Property(e => e.Origin).AsCheckedText(entity, "activity_events", "origin");
        entity.Property(e => e.Actor).AsCheckedText(entity, "activity_events", "actor");
        entity.Property(e => e.ToActor).AsCheckedText(entity, "activity_events", "to_actor");
        entity.Property(e => e.ReferenceType).HasMaxLength(60).HasColumnName("reference_type");
        entity.Property(e => e.ReferenceId).HasMaxLength(ActivityEvent.MaxReferenceLength).HasColumnName("reference_id");
        entity.Property(e => e.ReferenceSequence).HasColumnName("reference_sequence");
        entity.Property(e => e.SourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("source_sha256");
        entity.Property(e => e.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(e => e.PayloadJson).HasMaxLength(ActivityEvent.MaxPayloadLength).HasColumnName("payload_json");
        entity.Property(e => e.CreatedUtc).HasColumnName("created_utc");
        entity.Ignore(e => e.Label);
        entity.HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(e => new { e.ProjectId, e.Sequence }).HasDatabaseName("ix_activity_project_sequence");
    }
}

internal sealed class AgentRoleModelConfiguration : IEntityTypeConfiguration<AgentRoleModel>
{
    public void Configure(EntityTypeBuilder<AgentRoleModel> entity)
    {
        entity.ToTable("agent_role_models");
        entity.HasKey(m => new { m.ProjectId, m.Role });
        entity.Property(m => m.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(m => m.Role).AsCheckedText(entity, "agent_role_models", "role");
        entity.Property(m => m.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(m => m.UpdatedUtc).HasColumnName("updated_utc");
        entity.HasOne<Project>().WithMany().HasForeignKey(m => m.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class InferenceLeaseConfiguration : IEntityTypeConfiguration<InferenceLease>
{
    public void Configure(EntityTypeBuilder<InferenceLease> entity)
    {
        entity.ToTable("inference_leases");
        entity.HasKey(l => l.Id);
        entity.Property(l => l.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(l => l.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(l => l.Role).AsCheckedText(entity, "inference_leases", "role");
        entity.Property(l => l.ReferenceId).HasMaxLength(200).HasColumnName("reference_id");
        entity.Property(l => l.SourceSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("source_sha256");
        entity.Property(l => l.Model).HasMaxLength(160).HasColumnName("model");
        entity.Property(l => l.State).AsCheckedText(entity, "inference_leases", "state");
        entity.Property(l => l.StartedUtc).HasColumnName("started_utc");
        entity.Property(l => l.FinishedUtc).HasColumnName("finished_utc");
        entity.Property(l => l.ModelDigest).HasMaxLength(Sha256Hex.Length).HasColumnName("model_digest");
        entity.Property(l => l.ResponseSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("response_sha256");
        entity.HasOne<Project>().WithMany().HasForeignKey(l => l.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(l => new { l.ProjectId, l.StartedUtc }).HasDatabaseName("ix_inference_leases_project_started");
        entity.HasIndex(l => l.State).HasDatabaseName("ix_inference_leases_state");
    }
}
