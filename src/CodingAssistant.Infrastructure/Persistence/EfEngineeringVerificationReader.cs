using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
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
            EngineeringSourceFile[]? inheritedFiles = null;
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
                inheritedFiles = parentFiles.Select(file => file.AsSource()).ToArray();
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

            RepairCycleBinding? staged = null;
            if (inherited?.Kind == SourceInheritanceKind.Repair && run.JobId is { } cycle)
            {
                var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == cycle && j.ProjectId == projectId &&
                    j.Kind == RepairCycleHandler.JobKind, cancellation);
                if (job is not null)
                {
                    RepairCycleBinding? binding;
                    try
                    {
                        binding = JsonSerializer.Deserialize<RepairCycleJob>(job.PayloadJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))?.Binding;
                    }
                    catch (JsonException)
                    {
                        return false;
                    }
                    if (binding?.StagedProtocol is not null)
                    {
                        if (job.State != JobState.Succeeded || job.Attempt != 1 || job.MaxAttempts != 1 ||
                            binding.Digest() != job.BindingSha256 || binding.StagedProtocol != StagedRepairProtocol.Version ||
                            binding.DelegatedOrigin is not null || binding.ProjectId != projectId.Value || binding.ChildRunId != id ||
                            binding.ParentRunId != inherited.ParentRunId || binding.ParentSourceSha256 != expected ||
                            binding.PlanSha256 != run.PlanSha256 || binding.SpecificationSha256 != run.SpecificationSha256 ||
                            binding.ArchitectureSha256 != run.ArchitectureSha256 || binding.Model != run.Model ||
                            binding.ParentLineageSha256 != CanonicalJson.Hash(evidence.Take(evidence.Count - 1).ToList()).Value ||
                            !HexId.IsValid(binding.ProposalId) || !Sha256Hex.IsValid(binding.ModelDigest) ||
                            writes.Count != binding.AuthorizedPaths.Length || writes.Count is < 2 or > 3 || inheritedFiles is null)
                        {
                            return false;
                        }

                        try
                        {
                            await EfRepairCycleStore.RequireStagedSuccessorAsync(context, projectId, binding, cancellation);
                        }
                        catch (DomainException)
                        {
                            return false;
                        }

                        staged = binding;
                    }
                }
            }

            var accepted = await EfInferenceLeaseStore.AcceptedEngineeringAsync(context, projectId, id, cancellation);
            var stageIndex = 0;
            IReadOnlyList<EngineeringSourceFile> projection = inheritedFiles ?? [];
            if (staged is not null)
            {
                try
                {
                    StagedRepairProtocol.RequireEligible(projection, staged.AuthorizedPaths, true);
                }
                catch (DomainException)
                {
                    return false;
                }

                evidence.Add(staged.Digest());
            }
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

                if (staged is not null)
                {
                    var path = StagedRepairProtocol.OrderedPaths(staged.AuthorizedPaths)[stageIndex];
                    var replacement = files.SingleOrDefault(file => file.Path == path);
                    if (replacement is null || proof.WorkItemId != StagedRepairProtocol.WorkItem(staged.ProposalId, stageIndex + 1) ||
                        lease.ModelDigest != staged.ModelDigest || SourceFingerprints.Of(projection) != expected)
                    {
                        return false;
                    }

                    var change = new EngineeringFileChange(path, replacement.Purpose, replacement.Content);
                    try
                    {
                        var next = StagedRepairProtocol.Project(projection, path,
                            new EngineeringChangeSet("Read back staged replacement", [change], []));
                        if (StagedRepairProtocol.ChangeDigest(next.Changes.Files.Single()) != proof.ChangesSha256 ||
                            SourceFingerprints.Of(next.Projected) != write.AfterSourceSha256)
                        {
                            return false;
                        }

                        projection = next.Projected;
                        stageIndex++;
                    }
                    catch (DomainException)
                    {
                        return false;
                    }
                }
                else if (inherited?.Kind == SourceInheritanceKind.Repair && proof.WorkItemId.Count(ch => ch == ':') > 1)
                {
                    return false; // Staged receipts are never valid as legacy single-response repair evidence.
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

            if (staged is not null)
            {
                try
                {
                    StagedRepairProtocol.RequireComplete(inheritedFiles!, files.Where(file => staged.AuthorizedPaths.Contains(file.Path, StringComparer.Ordinal))
                        .Select(file => new EngineeringFileChange(file.Path, file.Purpose, file.Content)).ToArray());
                    if (stageIndex != writes.Count || SourceFingerprints.Of(projection) != SourceFingerprints.Of(files) ||
                        !projection.Select(file => (file.Path, file.Purpose, file.Sha256)).OrderBy(file => file.Path, StringComparer.Ordinal)
                            .SequenceEqual(files.Select(file => (file.Path, file.Purpose, file.Sha256)).OrderBy(file => file.Path, StringComparer.Ordinal)))
                    {
                        return false;
                    }
                }
                catch (DomainException)
                {
                    return false;
                }
            }

            return expected == SourceFingerprints.OfAny(files);
        }
    }
}
