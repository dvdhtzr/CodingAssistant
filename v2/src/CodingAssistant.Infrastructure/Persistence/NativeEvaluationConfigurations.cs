using System.Text.Json;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class NativeEvaluationReviewConfiguration : IEntityTypeConfiguration<NativeEvaluationReview>
{
    public void Configure(EntityTypeBuilder<NativeEvaluationReview> entity)
    {
        entity.ToTable("native_evaluation_reviews", table =>
            table.HasCheckConstraint("ck_native_evaluation_reviews_identity_json", "length(identity_json) BETWEEN 2 AND 8192"));
        entity.HasKey(r => r.Id);
        entity.Property(r => r.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(r => r.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(r => r.RunId).HasMaxLength(HexId.Length).HasColumnName("run_id");
        entity.Property(r => r.RequestId).HasMaxLength(HexId.Length).HasColumnName("request_id");
        entity.Property(r => r.Identity).HasConversion(NativeEvaluationIdentityConversion.Converter)
            .HasMaxLength(8192).HasColumnName("identity_json");
        entity.Property(r => r.IdentitySha256).HasMaxLength(Sha256Hex.Length).HasColumnName("identity_sha256");
        entity.Property(r => r.State).AsCheckedText(entity, "native_evaluation_reviews", "state").IsConcurrencyToken();
        entity.Property(r => r.CreatedUtc).HasColumnName("created_utc");
        entity.Property(r => r.UpdatedUtc).HasColumnName("updated_utc");
        entity.HasIndex(r => r.RequestId).IsUnique();
        entity.HasIndex(r => r.IdentitySha256).IsUnique();
        entity.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<EngineeringRun>().WithMany().HasForeignKey(r => r.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class NativeExecutionProposalConfiguration : IEntityTypeConfiguration<NativeExecutionProposal>
{
    public void Configure(EntityTypeBuilder<NativeExecutionProposal> entity)
    {
        entity.ToTable("native_execution_proposals", table =>
            table.HasCheckConstraint("ck_native_execution_proposals_identity_json", "length(identity_json) BETWEEN 2 AND 8192"));
        entity.HasKey(p => p.Id);
        entity.Property(p => p.Id).HasMaxLength(HexId.Length).HasColumnName("id");
        entity.Property(p => p.ReviewId).HasMaxLength(HexId.Length).HasColumnName("review_id");
        entity.Property(p => p.RequestId).HasMaxLength(HexId.Length).HasColumnName("request_id");
        entity.Property(p => p.Identity).HasConversion(NativeEvaluationIdentityConversion.Converter)
            .HasMaxLength(8192).HasColumnName("identity_json");
        entity.Property(p => p.AuthorizationSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("authorization_sha256");
        entity.Property(p => p.State).AsCheckedText(entity, "native_execution_proposals", "state").IsConcurrencyToken();
        entity.Property(p => p.CreatedUtc).HasColumnName("created_utc");
        entity.Property(p => p.UpdatedUtc).HasColumnName("updated_utc");
        entity.Ignore(p => p.ExecutionEnabled);
        entity.Ignore(p => p.RuntimeQualified);
        entity.Ignore(p => p.Verified);
        entity.HasIndex(p => p.RequestId).IsUnique();
        entity.HasIndex(p => p.ReviewId).IsUnique();
        entity.HasOne<NativeEvaluationReview>().WithMany().HasForeignKey(p => p.ReviewId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal static class NativeEvaluationIdentityConversion
{
    public static readonly ValueConverter<NativeEvaluationIdentity, string> Converter =
        new(identity => JsonSerializer.Serialize(identity, (JsonSerializerOptions?)null),
            json => JsonSerializer.Deserialize<NativeEvaluationIdentity>(json, (JsonSerializerOptions?)null)!);
}
