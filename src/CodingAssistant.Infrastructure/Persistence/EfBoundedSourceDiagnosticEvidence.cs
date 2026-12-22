using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Jobs;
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
                row.ReferenceId == prefix + receipt.Digest() && receipt.Matches(project, source) &&
                await HasAdmissionAsync(db, project, source, receipt, cancellation);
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
        if (!receipt.Matches(project, source) || !await HasAdmissionAsync(db, project, source, receipt, cancellation) ||
            await db.ActivityEvents.AnyAsync(row =>
            row.ProjectId == project && row.Kind == Kind && row.ReferenceType == ReferenceType &&
            row.ReferenceId != null && row.ReferenceId.StartsWith(prefix), cancellation))
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        ActivityLog.Append(db, ActivityEvent.Create(project, Kind, DateTimeOffset.UtcNow,
            new ActivityDetails(ReferenceType: ReferenceType, ReferenceId: prefix + receipt.Digest(),
                SourceSha256: receipt.SourceSha256, PayloadJson: JsonSerializer.Serialize(receipt, Json))));
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
    }

    private sealed record AdmissionEvidence(BoundedGenerationAdmission Grant, string RunId);

    private static async Task<bool> HasAdmissionAsync(AppDbContext db, ProjectId project, VerificationSource source,
        BoundedSourceDiagnosticReceipt receipt, CancellationToken cancellation)
    {
        // The marker can also be applied to model-free fixture plans. The actual
        // bounded commissioning profile additionally requires its exact admitted job.
        if (source.State.Planning.Specification?.Content.StartsWith(BoundedSourceDiagnostic.SpecificationPrefix, StringComparison.Ordinal) != true)
        {
            return true;
        }

        if (BoundedSourceDiagnostic.CorrectiveProfile(source.State))
        {
            return await EfCorrectiveQualificationEvidence.HasFinalAdmissionAsync(db, project, source, receipt, cancellation);
        }

        var runId = source.State.Run.Id;
        var admissions = await db.ActivityEvents.AsNoTracking().Where(row => row.ProjectId == project &&
            row.Kind == "BoundedGenerationAdmitted" && row.ReferenceType == "BoundedGeneration")
            .Take(2).ToListAsync(cancellation);
        if (admissions.Count != 1 || source.State.Run.JobId is not { } jobId)
        {
            return false;
        }

        var row = admissions[0];
        var admission = JsonSerializer.Deserialize<AdmissionEvidence>(row.PayloadJson, Json);
        var job = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(item => item.Id == jobId && item.ProjectId == project, cancellation);
        if (admission is null || admission.Grant is null || row.Actor != ActivityActor.Host ||
            row.Origin != ActivityOrigin.HostObservation || row.ReferenceId != runId || admission.RunId != runId ||
            admission.Grant.ProjectId != project.Value || admission.Grant.PlanSha256 != receipt.PlanSha256 ||
            admission.Grant.Model != source.State.Run.Model || admission.Grant.CommissionBindingSha256 != receipt.CommissionBindingSha256 ||
            job is null || job.Kind != EngineeringService.JobKind || job.State != JobState.Succeeded || job.Attempt != 1)
        {
            return false;
        }

        var payload = JsonSerializer.Deserialize<EngineeringRunJob>(job.PayloadJson, Json);
        return payload is not null && payload.ProjectId == project.Value && payload.RunId == runId &&
            payload.BoundedAdmissionSha256 == admission.Grant.Digest();
    }
}
