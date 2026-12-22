using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Reads exact source and its recorded ancestry; no execution, inference or retrospective provenance.</summary>
internal sealed class EfEngineeringVerificationReader(IDbContextFactory<AppDbContext> contexts) : IEngineeringVerificationReader
{
    public async Task<VerificationSource> ReadAsync(ProjectId projectId, string runId, CancellationToken cancellation)
    {
        _ = HexId.Require(runId);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var source = await ReadAsync(context, projectId, runId, cancellation);
        await transaction.CommitAsync(cancellation);
        return source;
    }

    internal static async Task<VerificationSource> ReadAsync(AppDbContext context, ProjectId projectId, string runId,
        CancellationToken cancellation, bool includeSourceDiagnostic = true)
    {
        var state = await EfEngineeringStore.LoadAsync(context, projectId, runId, cancellation);
        var latest = await context.EngineeringRuns.Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellation);
        var digest = await CaptureDigestAsync(context, projectId, runId, cancellation);
        var source = new VerificationSource(state, latest == runId, digest);
        return includeSourceDiagnostic && BoundedSourceDiagnostic.Required(source)
            ? source with { SourceDiagnosticCurrent = await EfBoundedSourceDiagnosticEvidence.IsCurrentAsync(context, projectId, source, cancellation) }
            : source;
    }

    private static async Task<string?> CaptureDigestAsync(AppDbContext context, ProjectId projectId, string runId,
        CancellationToken cancellation)
    {
        var ancestry = new EngineeringAncestryCheck(context, projectId, cancellation);
        return await ancestry.HoldsAsync(runId) ? CanonicalJson.Hash(ancestry.Evidence).Value : null;
    }
}
