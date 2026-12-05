using CodingAssistant.Domain;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Unregistered G1 storage primitive, exercised only with isolated fixture envelopes.
/// Qualification is a prerequisite, not a configuration setting. Caller must establish authorized
/// association, sanitization and current qualification before using this in production.</summary>
internal sealed class EfObservatoryCaptureStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock,
    long projectByteLimit = CaptureLimits.ContentBytesPerProject, long globalByteLimit = CaptureLimits.GlobalDiagnosticBytes)
{
    // Logical envelope accounting includes nonce and tag; this is not a physical SQLite file limit.
    private const int EnvelopeOverhead = ObservatoryCaptureCipher.NonceBytes + ObservatoryCaptureCipher.TagBytes;

    internal async Task<RecordingPolicy> ReadPolicyAsync(ProjectId project, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await RequireProjectAsync(db, project, cancellation);
        return await CurrentPolicyAsync(db, project, cancellation);
    }

    internal async Task<RecordingPolicy> ChangePolicyAsync(ProjectId project, long expectedRevision,
        RecordingLevel level, string? confirmation, bool qualified, CancellationToken cancellation,
        Func<bool>? stillAuthorized = null)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        // SQLite serializable write transaction: revision read and update share one writer reservation.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        await RequireProjectAsync(db, project, cancellation);
        var row = await db.ObservatoryPolicies.SingleOrDefaultAsync(p => p.ProjectId == project, cancellation);
        var current = row?.ToPolicy() ?? RecordingPolicy.Default(project);
        var next = current.Change(expectedRevision, level, confirmation, qualified);
        if (stillAuthorized is not null && !stillAuthorized())
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (row is null)
        {
            db.ObservatoryPolicies.Add(new ObservatoryPolicyRow(next));
        }
        else
        {
            row.Apply(next);
        }

        db.ActivityEvents.Add(ObservatoryAudit.Policy(current, next, clock.GetUtcNow()));
        await db.SaveChangesAsync(cancellation);
        if (stillAuthorized is not null && !stillAuthorized())
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await transaction.CommitAsync(cancellation);
        return next;
    }

    internal async Task<bool> AppendAsync(CaptureIdentity identity, ObservatoryEncryptedCapture envelope,
        bool qualified, CancellationToken cancellation)
    {
        if (!qualified)
        {
            return false;
        }

        var row = new ObservatoryCaptureRow(identity, envelope);
        if (projectByteLimit is <= 0 or > CaptureLimits.ContentBytesPerProject ||
            globalByteLimit is <= 0 or > CaptureLimits.GlobalDiagnosticBytes)
        {
            throw new InvalidOperationException("Invalid diagnostic storage limits.");
        }

        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var policy = await CurrentPolicyAsync(db, identity.ProjectId, cancellation);
        if (!identity.IsCurrent(policy, clock.GetUtcNow(), qualified))
        {
            return false;
        }

        // All retained encrypted rows count, including revoked and expired rows until deletion.
        var projectBytes = await db.ObservatoryCaptures.Where(c => c.ProjectId == identity.ProjectId)
            .SumAsync(c => (long)c.PlaintextBytes + EnvelopeOverhead, cancellation);
        var globalBytes = await db.ObservatoryCaptures
            .SumAsync(c => (long)c.PlaintextBytes + EnvelopeOverhead, cancellation);
        var added = (long)identity.PlaintextBytes + EnvelopeOverhead;
        if (added > projectByteLimit - projectBytes || added > globalByteLimit - globalBytes)
        {
            return false;
        }

        db.ObservatoryCaptures.Add(row);
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return true;
    }

    internal async Task<ObservatoryCaptureRow?> ReadEnvelopeAsync(ProjectId project, string captureId,
        bool qualified, CancellationToken cancellation)
    {
        if (!qualified || !HexId.IsValid(project.Value) || !HexId.IsValid(captureId))
        {
            return null;
        }

        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var policy = await CurrentPolicyAsync(db, project, cancellation);
        if (policy.Level == RecordingLevel.Operational)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var row = await db.ObservatoryCaptures.AsNoTracking().SingleOrDefaultAsync(c =>
            c.ProjectId == project && c.Id == captureId && c.PolicyRevision == policy.Revision &&
            c.Level == policy.Level && c.CreatedUtc <= now && c.ExpiresUtc > now, cancellation);
        if (row is null || row.SchemaVersion != CaptureIdentity.SchemaVersion ||
            !row.Identity().IsCurrent(policy, now, qualified))
        {
            return null;
        }

        // Encrypted envelope only. A later delivery boundary must recheck consent before releasing plaintext.
        await transaction.CommitAsync(cancellation);
        return row;
    }

    private static async Task<RecordingPolicy> CurrentPolicyAsync(AppDbContext db, ProjectId project,
        CancellationToken cancellation) =>
        (await db.ObservatoryPolicies.AsNoTracking().SingleOrDefaultAsync(p => p.ProjectId == project, cancellation))
            ?.ToPolicy() ?? RecordingPolicy.Default(project);

    private static async Task RequireProjectAsync(AppDbContext db, ProjectId project, CancellationToken cancellation)
    {
        if (!await db.Projects.AnyAsync(p => p.Id == project, cancellation))
        {
            throw new DomainException(ErrorCode.NotFound);
        }
    }
}
