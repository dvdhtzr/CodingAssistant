using System.Text.Json;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Authoritative, project-cascading consent and read-admission receipts.
/// No request body, confirmation text, bearer, plaintext, provider data or exception.</summary>
internal static class ObservatoryAudit
{
    internal const string PolicyKind = "ObservatoryRecordingPolicyChanged";
    internal const string ReadKind = "ObservatoryProtectedReadAdmitted";

    internal static ActivityEvent Policy(RecordingPolicy prior, RecordingPolicy next, DateTimeOffset now) =>
        ActivityEvent.Create(next.ProjectId, PolicyKind, now, new ActivityDetails(
            Actor: ActivityActor.HumanOwner, ReferenceType: "ObservatoryRecordingPolicy", ReferenceId: next.ProjectId.Value,
            PayloadJson: JsonSerializer.Serialize(new
            {
                previousRevision = prior.Revision,
                revision = next.Revision,
                previousLevel = prior.Level.ToString(),
                level = next.Level.ToString(),
            })));

    internal static ActivityEvent Read(ProjectId project, string invocationId, string? captureId,
        long revision, int count, DateTimeOffset now) =>
        ActivityEvent.Create(project, ReadKind, now, new ActivityDetails(
            Actor: ActivityActor.HumanOwner, ReferenceType: "ObservatoryProtectedRead", ReferenceId: invocationId,
            PayloadJson: JsonSerializer.Serialize(new
            {
                captureId,
                revision,
                count,
                operation = captureId is null ? "MetadataList" : "CaptureDetail",
            })));

    internal static ActivityEvent DiagnosticAccess(ProjectId project, string invocationId, string? captureId,
        long revision, int count, string operation, bool export, DateTimeOffset now) =>
        ActivityEvent.Create(project, export ? "ObservatoryProtectedExportAdmitted" : ReadKind, now, new ActivityDetails(
            Actor: ActivityActor.HumanOwner, ReferenceType: export ? "ObservatoryProtectedExport" : "ObservatoryProtectedRead",
            ReferenceId: invocationId, PayloadJson: JsonSerializer.Serialize(new
            {
                captureId,
                revision,
                count,
                operation,
            })));

    internal static ActivityEvent Purge(ProjectId project, long previousRevision, long revision,
        DiagnosticCleanupResult removed, DateTimeOffset now) =>
        ActivityEvent.Create(project, "ObservatoryProtectedPurge", now, new ActivityDetails(
            Actor: ActivityActor.HumanOwner, ReferenceType: "ObservatoryRecordingPolicy", ReferenceId: project.Value,
            PayloadJson: JsonSerializer.Serialize(new
            {
                previousRevision,
                revision,
                contentRemoved = removed.ContentRemoved,
                metadataRemoved = removed.MetadataRemoved,
                hasMore = removed.HasMore,
            })));
}
