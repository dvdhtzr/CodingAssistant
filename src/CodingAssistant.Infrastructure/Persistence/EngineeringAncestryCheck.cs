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

/// <summary>
/// Replays the recorded history of one run and its ancestors: every write must follow from the source before it and from
/// one accepted model reply. The collected evidence is hashed by the caller, so its content and order must not change.
/// </summary>
internal sealed class EngineeringAncestryCheck(AppDbContext context, ProjectId projectId, CancellationToken cancellation)
{
    private const int MaxDepth = 128;
    private const int MaxWrites = 4096;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HashSet<string> _visited = new(StringComparer.Ordinal);
    private readonly HashSet<string> _leases = new(StringComparer.Ordinal);
    private readonly List<string> _evidence = [];
    private int _totalWrites;

    public IReadOnlyList<string> Evidence => _evidence;

    public Task<bool> HoldsAsync(string runId) => CheckAsync(runId, 0);

    /// <summary>The source a run started from: nothing, or the exact files of its parent.</summary>
    private sealed record Start(string SourceSha256, EngineeringSourceInheritance? Inheritance, EngineeringSourceFile[]? Files)
    {
        public bool IsRepair => Inheritance?.Kind == SourceInheritanceKind.Repair;
    }

    private async Task<bool> CheckAsync(string id, int depth)
    {
        if (depth >= MaxDepth || !_visited.Add(id))
        {
            return false;
        }

        var run = await context.EngineeringRuns.SingleOrDefaultAsync(r => r.Id == id && r.ProjectId == projectId, cancellation);
        if (run is null || run.Status == EngineeringRunStatus.Running || EngineeringRunState.IsStoppedRepairPhase(run.Phase))
        {
            return false;
        }

        if (await FilesAsync(id) is not { } files || await StartAsync(run, depth) is not { } start)
        {
            return false;
        }

        AddRunEvidence(run, start.Inheritance);
        var writes = await context.EngineeringSourceWrites.Where(w => w.RunId == id)
            .OrderBy(w => w.Sequence).Take(MaxWrites + 1 - _totalWrites).ToListAsync(cancellation);
        _totalWrites += writes.Count;
        if (_totalWrites > MaxWrites || (writes.Count == 0 && start.Inheritance is null))
        {
            return false;
        }

        // A repair is a successful revision only once its scoped save with exact provenance has completed.
        if (start.IsRepair && (run.Status != EngineeringRunStatus.Generated ||
            run.Phase != EngineeringRunState.RepairSourceGeneratedPhase || writes.Count == 0))
        {
            return false;
        }

        var (valid, binding) = await StagedBindingAsync(run, start, writes.Count);
        if (!valid)
        {
            return false;
        }

        StagedReplay? staged = null;
        if (binding is not null)
        {
            staged = StagedReplay.Begin(binding, start.Files!, files);
            if (staged is null)
            {
                return false;
            }

            _evidence.Add(binding.Digest());
        }

        return await ReplayAsync(run, start, writes, staged) is { } final &&
            (staged is null || staged.Complete(writes.Count)) && final == SourceFingerprints.OfAny(files);
    }

    private async Task<EngineeringSourceFile[]?> FilesAsync(string runId)
    {
        var rows = await context.EngineeringRunFiles.Where(f => f.RunId == runId)
            .Take(EngineeringLimits.MaxDistinctFiles + 1).ToListAsync(cancellation);
        var files = rows.Select(f => f.AsSource()).ToArray();
        return files.Length is < 1 or > EngineeringLimits.MaxDistinctFiles ||
            files.Sum(f => (long)f.Content.Length) > EngineeringLimits.MaxTotalCharacters ||
            files.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Length ||
            files.Any(f => !SourceRules.IsSafePath(f.Path) || Sha256Hex.Of(f.Content).Value != f.Sha256)
                ? null
                : files;
    }

    private async Task<Start?> StartAsync(EngineeringRun run, int depth)
    {
        var inherited = await context.EngineeringSourceInheritance.SingleOrDefaultAsync(i => i.RunId == run.Id, cancellation);
        if (inherited is null)
        {
            return new(SourceFingerprints.OfAny([]), null, null);
        }

        var parent = await context.EngineeringRuns.SingleOrDefaultAsync(r => r.Id == inherited.ParentRunId &&
            r.ProjectId == projectId, cancellation);
        if (parent is null || parent.PlanRevision != run.PlanRevision || parent.PlanSha256 != run.PlanSha256 ||
            parent.SpecificationVersion != run.SpecificationVersion || parent.SpecificationSha256 != run.SpecificationSha256 ||
            parent.ArchitectureSha256 != run.ArchitectureSha256 || !await CheckAsync(parent.Id, depth + 1))
        {
            return null;
        }

        var rows = await context.EngineeringRunFiles.Where(f => f.RunId == parent.Id)
            .Take(EngineeringLimits.MaxDistinctFiles + 1).ToListAsync(cancellation);
        var files = rows.Select(f => f.AsSource()).ToArray();
        return inherited.SourceSha256 == SourceFingerprints.OfAny(files) ? new(inherited.SourceSha256, inherited, files) : null;
    }

    private void AddRunEvidence(EngineeringRun run, EngineeringSourceInheritance? inherited) =>
        _evidence.Add(CanonicalJson.Hash(new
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

    /// <summary>Reads the staged repair that produced a run. An unstaged run is valid and has no binding.</summary>
    private async Task<(bool Valid, RepairCycleBinding? Binding)> StagedBindingAsync(EngineeringRun run, Start start, int writes)
    {
        if (!start.IsRepair || run.JobId is not { } cycle)
        {
            return (true, null);
        }

        var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == cycle && j.ProjectId == projectId &&
            j.Kind == RepairCycleHandler.JobKind, cancellation);
        if (job is null)
        {
            return (true, null);
        }

        RepairCycleBinding? binding;
        try
        {
            binding = JsonSerializer.Deserialize<RepairCycleJob>(job.PayloadJson, Json)?.Binding;
        }
        catch (JsonException)
        {
            return (false, null);
        }

        if (binding?.StagedProtocol is null)
        {
            return (true, null);
        }

        if (job.State != JobState.Succeeded || job.Attempt != 1 || job.MaxAttempts != 1 ||
            binding.Digest() != job.BindingSha256 || !Matches(binding, run, start, writes))
        {
            return (false, null);
        }

        try
        {
            await EfRepairCycleStore.RequireStagedSuccessorAsync(context, projectId, binding, cancellation);
        }
        catch (DomainException)
        {
            return (false, null);
        }

        return (true, binding);
    }

    private bool Matches(RepairCycleBinding binding, EngineeringRun run, Start start, int writes) =>
        binding.StagedProtocol == StagedRepairProtocol.Version &&
        binding.DelegatedOrigin is null && binding.ProjectId == projectId.Value && binding.ChildRunId == run.Id &&
        binding.ParentRunId == start.Inheritance!.ParentRunId && binding.ParentSourceSha256 == start.SourceSha256 &&
        binding.PlanSha256 == run.PlanSha256 && binding.SpecificationSha256 == run.SpecificationSha256 &&
        binding.ArchitectureSha256 == run.ArchitectureSha256 && binding.Model == run.Model &&
        binding.ParentLineageSha256 == CanonicalJson.Hash(_evidence.Take(_evidence.Count - 1).ToList()).Value &&
        HexId.IsValid(binding.ProposalId) && Sha256Hex.IsValid(binding.ModelDigest) &&
        writes == binding.AuthorizedPaths.Length && writes is >= 2 and <= 3;

    /// <summary>Follows every write from the starting source. Returns the final source hash, or null when a link is missing.</summary>
    private async Task<string?> ReplayAsync(EngineeringRun run, Start start, IReadOnlyList<EngineeringSourceWrite> writes,
        StagedReplay? staged)
    {
        var accepted = await EfInferenceLeaseStore.AcceptedEngineeringAsync(context, projectId, run.Id, cancellation);
        var expected = start.SourceSha256;
        foreach (var write in writes)
        {
            if (write.LeaseId is not { } leaseId || !_leases.Add(leaseId) ||
                write.BeforeSourceSha256 != expected || !Sha256Hex.IsValid(write.AfterSourceSha256))
            {
                return null;
            }

            var proof = await context.EngineeringSourceProvenance.SingleOrDefaultAsync(p => p.LeaseId == leaseId &&
                p.RunId == run.Id, cancellation);
            var lease = accepted.SingleOrDefault(l => l.LeaseId == leaseId);
            if (proof is null || lease is null || proof.PlanSha256 != run.PlanSha256 ||
                proof.BeforeSourceSha256 != expected || proof.AfterSourceSha256 != write.AfterSourceSha256 ||
                !Sha256Hex.IsValid(proof.ChangesSha256) || lease.Model != run.Model ||
                lease.SourceSha256 != expected || lease.ReferenceId != EngineeringRunState.ReferenceFor(run.Id, proof.WorkItemId) ||
                !Sha256Hex.IsValid(lease.ModelDigest) || !Sha256Hex.IsValid(lease.ResponseSha256))
            {
                return null;
            }

            // Staged receipts are never valid as legacy single-response repair evidence.
            if (staged is null
                ? start.IsRepair && proof.WorkItemId.Count(ch => ch == ':') > 1
                : !staged.Follows(proof, lease.ModelDigest, expected))
            {
                return null;
            }

            _evidence.Add(CanonicalJson.Hash(new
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

        return expected;
    }

    /// <summary>Applies a staged repair again, one file per write, to the parent's files.</summary>
    private sealed class StagedReplay
    {
        private readonly RepairCycleBinding _binding;
        private readonly EngineeringSourceFile[] _parent;
        private readonly EngineeringSourceFile[] _files;
        private IReadOnlyList<EngineeringSourceFile> _projection;
        private int _stage;

        private StagedReplay(RepairCycleBinding binding, EngineeringSourceFile[] parent, EngineeringSourceFile[] files)
        {
            _binding = binding;
            _parent = parent;
            _files = files;
            _projection = parent;
        }

        public static StagedReplay? Begin(RepairCycleBinding binding, EngineeringSourceFile[] parent, EngineeringSourceFile[] files)
        {
            try
            {
                StagedRepairProtocol.RequireEligible(parent, binding.AuthorizedPaths, true);
                return new(binding, parent, files);
            }
            catch (DomainException)
            {
                return null;
            }
        }

        public bool Follows(EngineeringSourceProvenance proof, string? modelDigest, string before)
        {
            var path = StagedRepairProtocol.OrderedPaths(_binding.AuthorizedPaths)[_stage];
            var replacement = _files.SingleOrDefault(file => file.Path == path);
            if (replacement is null || proof.WorkItemId != StagedRepairProtocol.WorkItem(_binding.ProposalId, _stage + 1) ||
                modelDigest != _binding.ModelDigest || SourceFingerprints.Of(_projection) != before)
            {
                return false;
            }

            var change = new EngineeringFileChange(path, replacement.Purpose, replacement.Content);
            try
            {
                var next = StagedRepairProtocol.Project(_projection, path,
                    new EngineeringChangeSet("Read back staged replacement", [change], []));
                if (StagedRepairProtocol.ChangeDigest(next.Changes.Files.Single()) != proof.ChangesSha256 ||
                    SourceFingerprints.Of(next.Projected) != proof.AfterSourceSha256)
                {
                    return false;
                }

                _projection = next.Projected;
                _stage++;
                return true;
            }
            catch (DomainException)
            {
                return false;
            }
        }

        public bool Complete(int writes)
        {
            try
            {
                StagedRepairProtocol.RequireComplete(_parent, _files.Where(file => _binding.AuthorizedPaths.Contains(file.Path, StringComparer.Ordinal))
                    .Select(file => new EngineeringFileChange(file.Path, file.Purpose, file.Content)).ToArray());
            }
            catch (DomainException)
            {
                return false;
            }

            return _stage == writes && SourceFingerprints.Of(_projection) == SourceFingerprints.Of(_files) &&
                Listed(_projection).SequenceEqual(Listed(_files));
        }

        private static IEnumerable<(string Path, string Purpose, string Sha256)> Listed(IEnumerable<EngineeringSourceFile> files) =>
            files.Select(file => (file.Path, file.Purpose, file.Sha256)).OrderBy(file => file.Path, StringComparer.Ordinal);
    }
}
