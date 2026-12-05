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
internal sealed class EfProtectedCaptureReader(IDbContextFactory<AppDbContext> contexts,
    EfObservatoryCaptureStore store, WindowsObservatoryKeyStore keys, TimeProvider clock,
    Func<IReadOnlyList<string>> knownSecrets) : IProtectedCaptureReader
{
    private const int MaxList = 50;

    public Task<RecordingPolicy> ReadPolicyAsync(ProjectId project, CancellationToken cancellation) =>
        store.ReadPolicyAsync(project, cancellation);

    public async Task<bool> ListAsync(ProjectId project, string invocationId, long revision,
        Func<ProtectedCaptureList, CancellationToken, Task<bool>> deliver, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows() || !HexId.IsValid(project.Value) || !HexId.IsValid(invocationId) || revision <= 0)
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
        if (rows.Count == 0 || rows.Any(row => !row.IsCurrent(policy, clock.GetUtcNow(), true)))
        {
            return false;
        }

        cancellation.ThrowIfCancellationRequested();
        return await deliver(new ProtectedCaptureList(project.Value, invocationId, revision,
            rows.Take(MaxList).Select(ProtectedCaptureMetadata.From).ToArray(), rows.Count > MaxList), cancellation);
    }

    public async Task<bool> ReadAsync(ProjectId project, string invocationId, string captureId, long revision,
        Func<ProtectedCaptureDetail, CancellationToken, Task<bool>> deliver, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows() || !HexId.IsValid(project.Value) || !HexId.IsValid(invocationId) ||
            !HexId.IsValid(captureId) || revision <= 0)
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
