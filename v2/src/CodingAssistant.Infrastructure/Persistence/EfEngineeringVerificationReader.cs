using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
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
        CancellationToken cancellation)
    {
        var state = await EfEngineeringStore.LoadAsync(context, projectId, runId, cancellation);
        var latest = await context.EngineeringRuns.Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellation);
        var digest = await CaptureDigestAsync(context, projectId, runId, cancellation);
        return new VerificationSource(state, latest == runId, digest);
    }

    private static async Task<string?> CaptureDigestAsync(AppDbContext context, ProjectId projectId, string runId,
        CancellationToken cancellation)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var leases = new HashSet<string>(StringComparer.Ordinal);
        var evidence = new List<string>();
        var totalWrites = 0;
        return await CheckAsync(runId, 0) ? CanonicalJson.Hash(evidence).Value : null;

        async Task<bool> CheckAsync(string id, int depth)
        {
            if (depth >= 128 || !visited.Add(id))
            {
                return false;
            }

            var run = await context.EngineeringRuns.SingleOrDefaultAsync(r => r.Id == id && r.ProjectId == projectId, cancellation);
            if (run is null || run.Status == EngineeringRunStatus.Running || EngineeringRunState.IsStoppedRepairPhase(run.Phase))
            {
                return false;
            }

            var rows = await context.EngineeringRunFiles.Where(f => f.RunId == id)
                .Take(EngineeringLimits.MaxDistinctFiles + 1).ToListAsync(cancellation);
            var files = rows.Select(f => f.AsSource()).ToArray();
            if (files.Length is < 1 or > EngineeringLimits.MaxDistinctFiles ||
                files.Sum(f => (long)f.Content.Length) > EngineeringLimits.MaxTotalCharacters ||
                files.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Length ||
                files.Any(f => !SourceRules.IsSafePath(f.Path) || Sha256Hex.Of(f.Content).Value != f.Sha256))
            {
                return false;
            }

            var expected = SourceFingerprints.OfAny([]);
            var inherited = await context.EngineeringSourceInheritance.SingleOrDefaultAsync(i => i.RunId == id, cancellation);
            if (inherited is not null)
            {
                var parent = await context.EngineeringRuns.SingleOrDefaultAsync(r => r.Id == inherited.ParentRunId &&
                    r.ProjectId == projectId, cancellation);
                if (parent is null || parent.PlanRevision != run.PlanRevision || parent.PlanSha256 != run.PlanSha256 ||
                    parent.SpecificationVersion != run.SpecificationVersion || parent.SpecificationSha256 != run.SpecificationSha256 ||
                    parent.ArchitectureSha256 != run.ArchitectureSha256 || !await CheckAsync(parent.Id, depth + 1))
                {
                    return false;
                }

                var parentFiles = await context.EngineeringRunFiles.Where(f => f.RunId == parent.Id)
                    .Take(EngineeringLimits.MaxDistinctFiles + 1).ToListAsync(cancellation);
                if (inherited.SourceSha256 != SourceFingerprints.OfAny(parentFiles.Select(f => f.AsSource()).ToArray()))
                {
                    return false;
                }

                expected = inherited.SourceSha256;
            }

            evidence.Add(CanonicalJson.Hash(new
            {
                run.Id,
                ProjectId = projectId.Value,
                run.PlanRevision,
                run.PlanSha256,
                run.SpecificationVersion,
                run.SpecificationSha256,
                run.ArchitectureSha256,
                run.Model,
                Parent = inherited?.ParentRunId,
                Inherited = inherited?.SourceSha256,
                Kind = inherited?.Kind.ToString(),
            }).Value);

            var writes = await context.EngineeringSourceWrites.Where(w => w.RunId == id)
                .OrderBy(w => w.Sequence).Take(4097 - totalWrites).ToListAsync(cancellation);
            totalWrites += writes.Count;
            if (totalWrites > 4096 || (writes.Count == 0 && inherited is null))
            {
                return false;
            }

            // A repair is a successful revision only once its scoped save with exact provenance has completed.
            if (inherited?.Kind == SourceInheritanceKind.Repair &&
                (run.Status != EngineeringRunStatus.Generated || run.Phase != EngineeringRunState.RepairSourceGeneratedPhase ||
                    writes.Count == 0))
            {
                return false;
            }

            var accepted = await EfInferenceLeaseStore.AcceptedEngineeringAsync(context, projectId, id, cancellation);
            foreach (var write in writes)
            {
                if (write.LeaseId is not { } leaseId || !leases.Add(leaseId) ||
                    write.BeforeSourceSha256 != expected || !Sha256Hex.IsValid(write.AfterSourceSha256))
                {
                    return false;
                }

                var proof = await context.EngineeringSourceProvenance.SingleOrDefaultAsync(p => p.LeaseId == leaseId &&
                    p.RunId == id, cancellation);
                var lease = accepted.SingleOrDefault(l => l.LeaseId == leaseId);
                if (proof is null || lease is null || proof.PlanSha256 != run.PlanSha256 ||
                    proof.BeforeSourceSha256 != expected || proof.AfterSourceSha256 != write.AfterSourceSha256 ||
                    !Sha256Hex.IsValid(proof.ChangesSha256) || lease.Model != run.Model ||
                    lease.SourceSha256 != expected || lease.ReferenceId != EngineeringRunState.ReferenceFor(id, proof.WorkItemId) ||
                    !Sha256Hex.IsValid(lease.ModelDigest) || !Sha256Hex.IsValid(lease.ResponseSha256))
                {
                    return false;
                }

                evidence.Add(CanonicalJson.Hash(new
                {
                    write.Sequence,
                    write.BeforeSourceSha256,
                    write.AfterSourceSha256,
                    leaseId,
                    proof.WorkItemId,
                    proof.PlanSha256,
                    proof.ChangesSha256,
                    lease.Model,
                    lease.ModelDigest,
                    lease.ResponseSha256,
                }).Value);
                expected = write.AfterSourceSha256;
            }

            return expected == SourceFingerprints.OfAny(files);
        }
    }
}
