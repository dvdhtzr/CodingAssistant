using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfProtectedCaptureReader
{
    public Task<bool> InventoryAsync(ProjectId project, string invocationId, long revision,
        Func<DiagnosticInventory, CancellationToken, Task<bool>> deliver, CancellationToken cancellation) =>
        InventoryCoreAsync(project, invocationId, revision, false, deliver, cancellation);

    public Task<bool> ExportMetadataAsync(ProjectId project, string invocationId, long revision, string confirmation,
        Func<DiagnosticInventory, CancellationToken, Task<bool>> deliver, CancellationToken cancellation) =>
        string.Equals(confirmation, FormattableString.Invariant($"EXPORT {project.Value} {invocationId} {revision} METADATA"),
            StringComparison.Ordinal)
            ? InventoryCoreAsync(project, invocationId, revision, true, deliver, cancellation)
            : Task.FromResult(false);

    public Task<bool> ExportCaptureAsync(ProjectId project, string invocationId, string captureId, long revision, string confirmation,
        Func<ProtectedCaptureDetail, CancellationToken, Task<bool>> deliver, CancellationToken cancellation) =>
        string.Equals(confirmation, FormattableString.Invariant($"EXPORT {project.Value} {invocationId} {revision} CONTENT {captureId}"),
            StringComparison.Ordinal)
            ? ReadCoreAsync(project, invocationId, captureId, revision, true, deliver, cancellation)
            : Task.FromResult(false);

    private async Task<bool> InventoryCoreAsync(ProjectId project, string invocationId, long revision, bool export,
        Func<DiagnosticInventory, CancellationToken, Task<bool>> deliver, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows() || !HexId.IsValid(project.Value) || !HexId.IsValid(invocationId) || revision <= 0)
        {
            return false;
        }

        List<DiagnosticInventoryEntry> admitted;
        await using (var db = await InventoryContexts.CreateDbContextAsync(cancellation))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
            var policy = await CurrentAsync(db, project, revision, cancellation);
            if (policy is null)
            {
                return false;
            }

            admitted = await InventoryRowsAsync(db, policy, invocationId, cancellation);
            if (admitted.Count == 0)
            {
                return false;
            }

            ActivityLog.Append(db, ObservatoryAudit.DiagnosticAccess(project, invocationId, null, revision,
                Math.Min(admitted.Count, MaxList), export ? "MetadataExport" : "Inventory", export, InventoryClock.GetUtcNow()));
            await db.SaveChangesAsync(cancellation);
            await transaction.CommitAsync(cancellation);
        }

        await using var deliveryDb = await InventoryContexts.CreateDbContextAsync(cancellation);
        await using var reservation = await deliveryDb.Database.BeginTransactionAsync(cancellation);
        var current = await CurrentAsync(deliveryDb, project, revision, cancellation);
        if (current is null)
        {
            return false;
        }

        var rows = await InventoryRowsAsync(deliveryDb, current, invocationId, cancellation);
        if (!rows.SequenceEqual(admitted) || rows.Any(row => row.MetadataExpiresUtc <= InventoryClock.GetUtcNow()))
        {
            return false;
        }

        cancellation.ThrowIfCancellationRequested();
        return await deliver(new DiagnosticInventory(project.Value, invocationId, revision,
            rows.Take(MaxList).ToArray(), rows.Count > MaxList), cancellation);
    }

    private async Task<List<DiagnosticInventoryEntry>> InventoryRowsAsync(AppDbContext db, RecordingPolicy policy,
        string invocationId, CancellationToken cancellation)
    {
        var now = InventoryClock.GetUtcNow();
        var rows = await db.ObservatoryCaptureMetadata.AsNoTracking().Where(row =>
            row.ProjectId == policy.ProjectId && row.InvocationId == invocationId &&
            row.PolicyRevision == policy.Revision && row.Level == policy.Level &&
            row.CreatedUtc <= now && row.ExpiresUtc > now)
            .OrderBy(row => row.Round).ThenBy(row => row.Classification).ThenBy(row => row.Id)
            .Take(MaxList + 1).ToListAsync(cancellation);
        var result = new List<DiagnosticInventoryEntry>();
        foreach (var row in rows)
        {
            var identity = new CaptureIdentity(row.ProjectId, row.Id, row.InvocationId, row.Round, row.ConsultationOrdinal,
                row.PolicyRevision, row.Level, row.Classification, row.CreatedUtc, row.ContentExpiresUtc,
                row.Redacted, row.Truncated, row.PlaintextBytes);
            identity.Validate();
            if (!policy.Allows(identity.ProjectId, identity.PolicyRevision, identity.Classification, true) ||
                row.ExpiresUtc != row.CreatedUtc.AddDays(CaptureLimits.MetadataDays))
            {
                return [];
            }

            result.Add(new DiagnosticInventoryEntry(ProtectedCaptureMetadata.From(identity), row.ExpiresUtc));
        }

        return result;
    }
}
