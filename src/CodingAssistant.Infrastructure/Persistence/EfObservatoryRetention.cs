using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Bounded set-based deletes under the same SQLite writer reservation as admission,
/// read delivery and consent. Never touches authoritative project activity or leases.</summary>
internal sealed class EfObservatoryRetention(IDbContextFactory<AppDbContext> contexts, TimeProvider clock,
    int batchSize = 64) : IObservatoryRetention
{
    public async Task<DiagnosticCleanupResult> CleanupAsync(CancellationToken cancellation)
    {
        ValidateBatch();
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var now = clock.GetUtcNow();
        var content = db.ObservatoryCaptures.Where(row => row.ExpiresUtc <= now);
        var metadata = db.ObservatoryCaptureMetadata.Where(row => row.ExpiresUtc <= now);
        var removed = await DeleteBatchAsync(content, metadata, cancellation);
        await transaction.CommitAsync(cancellation);
        return removed;
    }

    public async Task<DiagnosticPurgeResult> PurgeAsync(ProjectId project, long expectedRevision, string confirmation,
        Func<bool> stillAuthorized, CancellationToken cancellation)
    {
        ValidateBatch();
        if (!OperatingSystem.IsWindows() || !stillAuthorized() || !HexId.IsValid(project.Value))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        if (!await db.Projects.AnyAsync(p => p.Id == project, cancellation))
        {
            throw new DomainException(ErrorCode.NotFound);
        }

        var row = await db.ObservatoryPolicies.SingleOrDefaultAsync(p => p.ProjectId == project, cancellation);
        var current = row?.ToPolicy() ?? RecordingPolicy.Default(project);
        if (current.Revision != expectedRevision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        // Purge is separate from revocation. Require already-Operational consent to
        // exclude active capture, and a distinct exact confirmation for every batch.
        if (current.Level != RecordingLevel.Operational || !stillAuthorized())
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (!string.Equals(confirmation, FormattableString.Invariant($"PURGE {project.Value} {expectedRevision}"),
            StringComparison.Ordinal))
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var next = current.Change(expectedRevision, RecordingLevel.Operational,
            current.ConfirmationFor(RecordingLevel.Operational), false);
        var removed = await DeleteBatchAsync(db.ObservatoryCaptures.Where(c => c.ProjectId == project),
            db.ObservatoryCaptureMetadata.Where(c => c.ProjectId == project), cancellation);
        if (row is null)
        {
            db.ObservatoryPolicies.Add(new ObservatoryPolicyRow(next));
        }
        else
        {
            row.Apply(next);
        }

        ActivityLog.Append(db, ObservatoryAudit.Policy(current, next, clock.GetUtcNow()));
        ActivityLog.Append(db, ObservatoryAudit.Purge(project, current.Revision, next.Revision, removed, clock.GetUtcNow()));
        await db.SaveChangesAsync(cancellation);
        if (!stillAuthorized())
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await transaction.CommitAsync(cancellation);
        return new DiagnosticPurgeResult(project.Value, next.Revision, removed.ContentRemoved, removed.MetadataRemoved, removed.HasMore);
    }

    private void ValidateBatch()
    {
        if (batchSize is < 1 or > 64)
        {
            throw new InvalidOperationException("Invalid diagnostic cleanup batch.");
        }
    }

    private async Task<DiagnosticCleanupResult> DeleteBatchAsync(IQueryable<ObservatoryCaptureRow> content,
        IQueryable<ObservatoryCaptureMetadataRow> metadata, CancellationToken cancellation)
    {
        var bodies = await content.OrderBy(c => c.ExpiresUtc).ThenBy(c => c.ProjectId).ThenBy(c => c.Id)
            .Take(batchSize).ExecuteDeleteAsync(cancellation);
        var headers = await metadata.OrderBy(c => c.ExpiresUtc).ThenBy(c => c.ProjectId).ThenBy(c => c.Id)
            .Take(batchSize).ExecuteDeleteAsync(cancellation);
        return new DiagnosticCleanupResult(bodies, headers,
            await content.AnyAsync(cancellation) || await metadata.AnyAsync(cancellation));
    }
}
