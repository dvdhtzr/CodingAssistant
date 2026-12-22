using System.Security.Cryptography;
using System.Text.Json;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Qualification-only read composition. No production registration, no key creation,
/// no plaintext cache. The same SQLite writer reservation that serializes consent changes
/// is held through bounded delivery, so a completed revoke cannot precede delivery.</summary>
internal sealed partial class EfProtectedCaptureReader(IDbContextFactory<AppDbContext> contexts,
    EfObservatoryCaptureStore store, WindowsObservatoryKeyStore keys, TimeProvider clock,
    Func<IReadOnlyList<string>> knownSecrets) : IProtectedCaptureReader, IObservatoryDiagnosticAccess
{
    private const int MaxList = 50;

    private IDbContextFactory<AppDbContext> InventoryContexts => contexts;

    private TimeProvider InventoryClock => clock;

    public Task<RecordingPolicy> ReadPolicyAsync(ProjectId project, CancellationToken cancellation) =>
        store.ReadPolicyAsync(project, cancellation);

    public async Task<bool> ListAsync(ProjectId project, string invocationId, long revision,
        Func<ProtectedCaptureList, CancellationToken, Task<bool>> deliver, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows() || !HexId.IsValid(project.Value) || !HexId.IsValid(invocationId) || revision <= 0)
        {
            return false;
        }

        var admitted = await AdmitAsync(project, invocationId, null, revision, cancellation);
        if (admitted is null)
        {
            return false;
        }

        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var policy = await CurrentAsync(db, project, revision, cancellation);
        if (policy is null)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        // Deliberately project only metadata: the list query never loads encrypted bodies.
        var rows = await CurrentRows(db, policy, invocationId, now)
            .OrderBy(c => c.Round).ThenBy(c => c.Classification).ThenBy(c => c.Id).Take(MaxList + 1)
            .Select(c => new CaptureIdentity(c.ProjectId, c.Id, c.InvocationId, c.Round, c.ConsultationOrdinal,
                c.PolicyRevision, c.Level, c.Classification, c.CreatedUtc, c.ExpiresUtc,
                c.Redacted, c.Truncated, c.PlaintextBytes)).ToListAsync(cancellation);
        if (!rows.Select(row => row.CaptureId).SequenceEqual(admitted) ||
            rows.Any(row => !row.IsCurrent(policy, clock.GetUtcNow(), true)))
        {
            return false;
        }

        cancellation.ThrowIfCancellationRequested();
        return await deliver(new ProtectedCaptureList(project.Value, invocationId, revision,
            rows.Take(MaxList).Select(ProtectedCaptureMetadata.From).ToArray(), rows.Count > MaxList), cancellation);
    }

    public Task<bool> ReadAsync(ProjectId project, string invocationId, string captureId, long revision,
        Func<ProtectedCaptureDetail, CancellationToken, Task<bool>> deliver, CancellationToken cancellation) =>
        ReadCoreAsync(project, invocationId, captureId, revision, false, deliver, cancellation);

    private async Task<bool> ReadCoreAsync(ProjectId project, string invocationId, string captureId, long revision,
        bool export, Func<ProtectedCaptureDetail, CancellationToken, Task<bool>> deliver, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows() || !HexId.IsValid(project.Value) || !HexId.IsValid(invocationId) ||
            !HexId.IsValid(captureId) || revision <= 0)
        {
            return false;
        }

        if (await AdmitAsync(project, invocationId, captureId, revision, cancellation, export) is null)
        {
            return false;
        }

        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var policy = await CurrentAsync(db, project, revision, cancellation);
        if (policy is null)
        {
            return false;
        }

        var row = await CurrentRows(db, policy, invocationId, clock.GetUtcNow())
            .SingleOrDefaultAsync(c => c.Id == captureId, cancellation);
        if (row is null)
        {
            return false;
        }

        var identity = row.Identity();
        if (!identity.IsCurrent(policy, clock.GetUtcNow(), true))
        {
            return false;
        }

        var key = keys.Open();
        try
        {
            var clear = ObservatoryCaptureCipher.Decrypt(identity, row.Envelope(), key);
            try
            {
                using var document = JsonDocument.Parse(clear, new JsonDocumentOptions { MaxDepth = 32 });
                if (!CaptureSanitizer.SafeReadback(identity, document.RootElement, knownSecrets()) ||
                    !identity.IsCurrent(policy, clock.GetUtcNow(), true))
                {
                    return false;
                }

                cancellation.ThrowIfCancellationRequested();
                // The document and plaintext are valid only during this awaited callback.
                // Policy writes cannot overtake delivery; expiry is checked immediately above.
                return await deliver(new ProtectedCaptureDetail(project.Value, ProtectedCaptureMetadata.From(identity),
                    document.RootElement), cancellation);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(clear);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    // Commit an admission receipt BEFORE acquiring the delivery reservation. A crash,
    // missing key or subsequent revoke can leave an admitted attempt without delivery,
    // never a delivery without a durable receipt. Requery current scope in the second
    // transaction; for lists require the same ordered bounded set of identifiers.
    private async Task<string[]?> AdmitAsync(ProjectId project, string invocationId, string? captureId, long revision,
        CancellationToken cancellation, bool export = false)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var policy = await CurrentAsync(db, project, revision, cancellation);
        if (policy is null)
        {
            return null;
        }

        var query = CurrentRows(db, policy, invocationId, clock.GetUtcNow());
        if (captureId is not null)
        {
            query = query.Where(row => row.Id == captureId);
        }

        var ids = await query.OrderBy(c => c.Round).ThenBy(c => c.Classification).ThenBy(c => c.Id)
            .Take(MaxList + 1).Select(c => c.Id).ToArrayAsync(cancellation);
        if (ids.Length == 0)
        {
            return null;
        }

        ActivityLog.Append(db, export
            ? ObservatoryAudit.DiagnosticAccess(project, invocationId, captureId, revision, 1, "CaptureExport", true, clock.GetUtcNow())
            : ObservatoryAudit.Read(project, invocationId, captureId, revision, Math.Min(ids.Length, MaxList), clock.GetUtcNow()));
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return ids;
    }

    private static async Task<RecordingPolicy?> CurrentAsync(AppDbContext db, ProjectId project, long revision,
        CancellationToken cancellation)
    {
        var row = await db.ObservatoryPolicies.AsNoTracking().SingleOrDefaultAsync(p =>
            p.ProjectId == project && p.Revision == revision && p.Level != RecordingLevel.Operational, cancellation);
        return row?.ToPolicy();
    }

    private static IQueryable<ObservatoryCaptureRow> CurrentRows(AppDbContext db, RecordingPolicy policy,
        string invocationId, DateTimeOffset now) =>
        db.ObservatoryCaptures.AsNoTracking().Where(c => c.ProjectId == policy.ProjectId &&
            c.InvocationId == invocationId && c.PolicyRevision == policy.Revision && c.Level == policy.Level &&
            c.SchemaVersion == CaptureIdentity.SchemaVersion && c.CreatedUtc <= now && c.ExpiresUtc > now);
}
