using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Append-only owner-local observation. No HTTP writer, inference, runtime authority, or schema changes.</summary>
internal static class EfBoundedSourceDiagnosticEvidence
{
    private const string Kind = "BoundedSourceDiagnosticRecorded";
    private const string ReferenceType = "BoundedSourceDiagnostic";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static async Task<bool> IsCurrentAsync(AppDbContext db, ProjectId project, VerificationSource source,
        CancellationToken cancellation)
    {
        var prefix = source.State.Run.Id + ":";
        var rows = await db.ActivityEvents.AsNoTracking().Where(row => row.ProjectId == project && row.Kind == Kind &&
            row.ReferenceType == ReferenceType && row.ReferenceId != null && row.ReferenceId.StartsWith(prefix))
            .Take(2).ToListAsync(cancellation);
        if (rows.Count != 1)
        {
            return false;
        }

        var row = rows[0];
        try
        {
            var receipt = JsonSerializer.Deserialize<BoundedSourceDiagnosticReceipt>(row.PayloadJson, Json);
            return receipt is not null && row.Actor == ActivityActor.Host && row.Origin == ActivityOrigin.HostObservation &&
                row.Model is null && row.SourceSha256 == receipt.SourceSha256 &&
                row.ReferenceId == prefix + receipt.Digest() && receipt.Matches(project, source);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static async Task RecordAsync(AppDbContext db, ProjectId project, BoundedSourceDiagnosticReceipt receipt,
        CancellationToken cancellation)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, receipt.RunId, cancellation);
        var prefix = receipt.RunId + ":";
        if (!receipt.Matches(project, source) || await db.ActivityEvents.AnyAsync(row =>
            row.ProjectId == project && row.Kind == Kind && row.ReferenceType == ReferenceType &&
            row.ReferenceId != null && row.ReferenceId.StartsWith(prefix), cancellation))
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        db.ActivityEvents.Add(ActivityEvent.Create(project, Kind, DateTimeOffset.UtcNow,
            new ActivityDetails(ReferenceType: ReferenceType, ReferenceId: prefix + receipt.Digest(),
                SourceSha256: receipt.SourceSha256, PayloadJson: JsonSerializer.Serialize(receipt, Json))));
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
    }
}
