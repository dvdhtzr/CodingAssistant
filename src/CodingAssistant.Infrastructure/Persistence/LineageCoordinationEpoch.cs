using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Append-only receipt for a committed coordination transition. Does not grant source-write permission.</summary>
internal sealed class LineageCoordinationEpoch
{
    private LineageCoordinationEpoch()
    {
        AuthorizationId = PreviousSessionId = ChildSessionId = ReceiptJson = ReceiptSha256 = "";
    }

    public string AuthorizationId { get; private set; }
    public int Admission { get; private set; }
    public ProjectId ProjectId { get; private set; }
    public string PreviousSessionId { get; private set; }
    public string ChildSessionId { get; private set; }
    public string ReceiptJson { get; private set; }
    public string ReceiptSha256 { get; private set; }
    public DateTimeOffset CreatedUtc { get; private set; }

    internal static LineageCoordinationEpoch Create(LineageRepairAuthorization authority,
        LineageCoordinationHandoff receipt, DateTimeOffset now)
    {
        authority.RequireActive();
        if (receipt.AuthorizationSha256 != authority.ApprovalSha256 || receipt.Parent.ProjectId != authority.ProjectId ||
            receipt.Child.ProjectId != authority.ProjectId || receipt.Admission != authority.Admissions().Count)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var json = JsonSerializer.Serialize(receipt);
        if (json.Length > 8192)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        return new()
        {
            AuthorizationId = authority.Id,
            Admission = receipt.Admission,
            ProjectId = authority.ProjectId,
            PreviousSessionId = receipt.PreviousSessionId,
            ChildSessionId = receipt.ChildSessionId,
            ReceiptJson = json,
            ReceiptSha256 = receipt.Digest(),
            CreatedUtc = now,
        };
    }

    internal LineageCoordinationHandoff Receipt()
    {
        if (ReceiptJson.Length > 8192)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var receipt = JsonSerializer.Deserialize<LineageCoordinationHandoff>(ReceiptJson)
            ?? throw new DomainException(ErrorCode.SourceChanged);
        if (receipt.Digest() != ReceiptSha256 || receipt.Admission != Admission ||
            receipt.Parent.ProjectId != ProjectId || receipt.Child.ProjectId != ProjectId ||
            receipt.PreviousSessionId != PreviousSessionId || receipt.ChildSessionId != ChildSessionId)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return receipt;
    }
}

internal sealed class LineageCoordinationEpochConfiguration : IEntityTypeConfiguration<LineageCoordinationEpoch>
{
    public void Configure(EntityTypeBuilder<LineageCoordinationEpoch> entity)
    {
        entity.ToTable("lineage_coordination_epochs", table =>
        {
            table.HasCheckConstraint("ck_lineage_epoch_admission", "admission >= 1 AND admission <= 8");
            table.HasCheckConstraint("ck_lineage_epoch_size", "length(receipt_json) <= 8192");
        });
        entity.HasKey(r => new { r.AuthorizationId, r.Admission });
        entity.Property(r => r.AuthorizationId).HasColumnName("authorization_id").HasMaxLength(HexId.Length);
        entity.Property(r => r.Admission).HasColumnName("admission");
        entity.Property(r => r.ProjectId).HasColumnName("project_id").HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length);
        entity.Property(r => r.PreviousSessionId).HasColumnName("previous_session_id").HasMaxLength(HexId.Length);
        entity.Property(r => r.ChildSessionId).HasColumnName("child_session_id").HasMaxLength(HexId.Length);
        entity.Property(r => r.ReceiptJson).HasColumnName("receipt_json").HasMaxLength(8192);
        entity.Property(r => r.ReceiptSha256).HasColumnName("receipt_sha256").HasMaxLength(Sha256Hex.Length);
        entity.Property(r => r.CreatedUtc).HasColumnName("created_utc");
        entity.HasOne<LineageRepairAuthorization>().WithMany().HasForeignKey(r => r.AuthorizationId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<CollaborationSession>().WithMany().HasForeignKey(r => r.PreviousSessionId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<CollaborationSession>().WithMany().HasForeignKey(r => r.ChildSessionId).OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex(r => r.PreviousSessionId).IsUnique();
        entity.HasIndex(r => r.ChildSessionId).IsUnique();
        entity.HasIndex(r => r.ProjectId);
    }
}
