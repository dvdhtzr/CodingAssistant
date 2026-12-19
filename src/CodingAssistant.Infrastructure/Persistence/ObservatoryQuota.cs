using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Logical diagnostic charges, not SQLite physical allocation. Fixed 512-byte
/// charge per bounded metadata record (both envelope header and independent inventory).
/// Authoritative activity, policies, leases and audit are excluded, never evicted.</summary>
internal static class ObservatoryQuota
{
    internal const long MetadataRowBytes = 512;
    internal const int EnvelopeOverhead = ObservatoryCaptureCipher.NonceBytes + ObservatoryCaptureCipher.TagBytes;

    internal static async Task<bool> AllowsAsync(AppDbContext db, CaptureIdentity identity,
        long contentLimit, long globalLimit, long metadataLimit, CancellationToken cancellation)
    {
        var project = identity.ProjectId;
        var captures = db.ObservatoryCaptures.Where(c => c.ProjectId == project);
        var metadata = db.ObservatoryCaptureMetadata.Where(c => c.ProjectId == project);
        var projectContent = await captures.SumAsync(c => (long)c.PlaintextBytes + EnvelopeOverhead, cancellation);
        var projectMetadata = (await captures.LongCountAsync(cancellation) +
            await metadata.LongCountAsync(cancellation)) * MetadataRowBytes;
        var globalContentAndHeaders = await db.ObservatoryCaptures
            .SumAsync(c => (long)c.PlaintextBytes + EnvelopeOverhead + MetadataRowBytes, cancellation);
        var globalMetadata = await db.ObservatoryCaptureMetadata.LongCountAsync(cancellation) * MetadataRowBytes;
        var addedContent = (long)identity.PlaintextBytes + EnvelopeOverhead;
        var addedMetadata = 2 * MetadataRowBytes;
        return addedContent <= contentLimit - projectContent &&
            addedMetadata <= metadataLimit - projectMetadata &&
            addedContent + addedMetadata <= globalLimit - globalContentAndHeaders - globalMetadata;
    }
}
