using System.Text.Json;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EfRepairRecheckStore(IDbContextFactory<AppDbContext> contexts) : IRepairRecheckStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<(JobId Id, bool Created)> AdmitAsync(ProjectId project, JobId cycle, DateTimeOffset now,
        CancellationToken cancellation)
    {
        // The cycle must be a succeeded, current repair; its exact binding is captured in the recheck's payload.
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var work = await EfRepairCycleStore.RequireRecheckInTransactionAsync(context, project, cycle, cancellation);
        var lineage = work.Binding.DelegatedOrigin?.Lineage is not null;
        var payload = JsonSerializer.Serialize(new RepairRecheckJob(cycle.Value, work.Binding.Digest(),
            lineage ? work.Child.SourceFingerprint() : null, lineage ? work.LineageSha256 : null), Json);
        var binding = Sha256Hex.Of(payload);
        var existing = await context.RepairRechecks.AsNoTracking()
            .SingleOrDefaultAsync(r => r.CycleId == cycle && r.ProjectId == project, cancellation);
        if (existing is not null)
        {
            return (existing.Id, false);
        }

        var job = Job.Create(RepairRecheckHandler.JobKind, project, payload, binding, 1, now);
        JobTable.Add(context, job);
        context.RepairRechecks.Add(RepairRecheck.Create(job.Id, project, cycle, binding.Value, now));
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return (job.Id, true);
    }

    public async Task<RepairRecheckJobView?> LatestAsync(ProjectId project, JobId cycle, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var row = await context.RepairRechecks.AsNoTracking()
            .SingleOrDefaultAsync(r => r.CycleId == cycle && r.ProjectId == project, cancellation);
        return row is null ? null : await ViewAsync(context, row, cancellation);
    }

    public async Task<RepairRecheckJobView> GetAsync(ProjectId project, JobId recheck, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var row = await context.RepairRechecks.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == recheck && r.ProjectId == project, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        return await ViewAsync(context, row, cancellation);
    }

    public async Task<RepairRecheckWork> RequireWorkAsync(ProjectId project, JobId recheck, string? binding,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var row = await context.RepairRechecks.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == recheck && r.ProjectId == project, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == recheck, cancellation);
        if (job.State != JobState.Running || binding is null || job.BindingSha256 != binding || row.VerdictsJson is not null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var work = await EfRepairCycleStore.RequireRecheckInTransactionAsync(context, project, row.CycleId, cancellation);
        RequireBinding(job, row, work);
        await transaction.CommitAsync(cancellation);
        return work;
    }

    public async Task CompleteAsync(ProjectId project, JobId recheck, string? binding, IReadOnlyList<RepairRecheckFindingView> findings,
        DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var row = await context.RepairRechecks.SingleOrDefaultAsync(r => r.Id == recheck && r.ProjectId == project, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == recheck, cancellation);
        if (job.State != JobState.Running || binding is null || job.BindingSha256 != binding)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var work = await EfRepairCycleStore.RequireRecheckInTransactionAsync(context, project, row.CycleId, cancellation);
        RequireBinding(job, row, work);
        if (work.Binding.DelegatedOrigin?.Lineage is not null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (findings.Count != work.Findings.Count ||
            findings.Select(f => (f.ReviewId, f.Path, f.FindingIndex)).Distinct().Count() != findings.Count ||
            work.Findings.Any(expected => !findings.Any(actual => actual.ReviewId == expected.ReviewId &&
                actual.Path == expected.Finding.Path && actual.FindingIndex == expected.FindingIndex &&
                actual.Origin == expected.Finding.Origin &&
                actual.Gate == RepairRecheckGate.Evaluate(expected.Finding, work.Child.Sources, work.Binding.AuthorizedPaths) &&
                actual.State == "Open" && actual.Receipt is null &&
                (actual.Gate == RepairRecheckGate.Passed ? actual.Verdict is "Addressed" or "NotAddressed" or "UnableToDetermine" :
                    actual.Gate == RepairRecheckGate.OutOfScope ? actual.Verdict == "NotChecked" : actual.Verdict == "NotAddressed"))))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        // Optional observation evidence is independently checked against the actual accepted batch lease.
        // Unavailable or conflicting metadata is omitted; the pre-existing verdict authority is unchanged.
        var checkedFindings = new List<RepairRecheckFindingView>(findings.Count);
        foreach (var finding in findings)
        {
            var proof = finding.Observation;
            var groups = findings.Where(f => f.Gate == RepairRecheckGate.Passed && f.Origin == finding.Origin)
                .Select(f => f.Path).Distinct(StringComparer.Ordinal).Count();
            var reference = OrdinaryRecheckReference.For(work.Binding.ChildRunId, recheck, finding.Origin, finding.Path, groups);
            if (proof is not null && (finding.Gate != RepairRecheckGate.Passed ||
                !Enum.TryParse<AgentRole>(finding.Origin, out var role) ||
                !HexId.IsValid(proof.LeaseId) || !Sha256Hex.IsValid(proof.ModelDigest) || !Sha256Hex.IsValid(proof.ResponseSha256) ||
                proof.SourceSha256 != work.Child.SourceFingerprint() || proof.ChildLineageSha256 != work.LineageSha256 ||
                proof.ReferenceSha256 != Sha256Hex.Of(reference).Value ||
                !await context.InferenceLeases.AnyAsync(l => l.ProjectId == project && l.Id == proof.LeaseId &&
                    l.Role == role && l.ReferenceId == reference &&
                    l.Model == proof.Model && l.ModelDigest == proof.ModelDigest && l.ResponseSha256 == proof.ResponseSha256 &&
                    l.SourceSha256 == proof.SourceSha256 && l.State == InferenceLeaseState.ResponseAccepted, cancellation)))
            {
                proof = null;
            }

            checkedFindings.Add(finding with { Observation = proof });
        }

        await SaveAsync(context, row, checkedFindings, now, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public async Task CompleteLineageAsync(ProjectId project, JobId recheck, string? binding,
        IReadOnlyList<LineageRecheckSubmission> submissions, DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var row = await context.RepairRechecks.SingleOrDefaultAsync(r => r.Id == recheck && r.ProjectId == project, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var job = await context.Jobs.SingleAsync(j => j.Id == recheck && j.ProjectId == project, cancellation);
        if (job.State != JobState.Running || binding is null || job.BindingSha256 != binding || row.VerdictsJson is not null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var work = await EfRepairCycleStore.RequireRecheckInTransactionAsync(context, project, row.CycleId, cancellation);
        RequireBinding(job, row, work);
        if (work.Binding.DelegatedOrigin?.Lineage is null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var findings = await LineageRecheckEvidence.BuildAsync(context, job, work, submissions, cancellation);
        await SaveAsync(context, row, findings, now, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    private static void RequireBinding(Job job, RepairRecheck row, RepairRecheckWork work)
    {
        var payload = JsonSerializer.Deserialize<RepairRecheckJob>(job.PayloadJson, Json);
        var lineage = work.Binding.DelegatedOrigin?.Lineage is not null;
        if (job.Kind != RepairRecheckHandler.JobKind || job.ProjectId != row.ProjectId || (lineage && job.Attempt != 1) ||
            job.BindingSha256 != row.BindingSha256 || Sha256Hex.Of(job.PayloadJson).Value != job.BindingSha256 ||
            payload is null || payload.CycleId != row.CycleId.Value || payload.CycleBindingSha256 != work.Binding.Digest() ||
            payload.ChildSourceSha256 != (lineage ? work.Child.SourceFingerprint() : null) ||
            payload.ChildLineageSha256 != (lineage ? work.LineageSha256 : null))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    private static async Task SaveAsync(AppDbContext context, RepairRecheck row, IReadOnlyList<RepairRecheckFindingView> findings,
        DateTimeOffset now, CancellationToken cancellation)
    {
        var verdictsJson = JsonSerializer.Serialize(findings, Json);
        row.Complete(verdictsJson, Sha256Hex.Of(verdictsJson).Value, now);
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
    }

    private static async Task<RepairRecheckJobView> ViewAsync(AppDbContext context, RepairRecheck row, CancellationToken cancellation)
    {
        var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == row.Id, cancellation);
        var findings = row.VerdictsJson is null
            ? null
            : JsonSerializer.Deserialize<List<RepairRecheckFindingView>>(row.VerdictsJson, Json);
        return new RepairRecheckJobView(row.Id.Value, row.CycleId.Value, job.State.ToString(), row.CreatedUtc, findings);
    }
}
