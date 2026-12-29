using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfBehavioralReviewStore
{
    private const string DiscrepancyKind = "BehavioralDiscrepancyResolved";
    private const string DiscrepancyReference = "BehavioralAdvisoryReview";
    private const string AcceptMatched = "AcceptMatchedStaticEvidence";

    private sealed record StoredDecision(BehavioralDiscrepancy Discrepancy, string Decision, string DecisionSha256);

    public Task<(JobId Id, bool Created)> AdmitAdvisoryAsync(ProjectId project, string mappingId, string model, string digest,
        CancellationToken cancellation) => WithMappingAsync(project, mappingId, async (db, mapping) =>
        {
            if (model != defaults.ForRole(AgentRole.QaEngineer) || !ModelName.IsValidLocal(model) || !Sha256Hex.IsValid(digest))
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            var request = RequestFor(mapping);
            var input = await CaptureAsync(db, inspector, project, request, cancellation);
            var binding = new BehavioralReviewBinding(request, input.InputSha256, input.ContractSha256, input.EvaluatorSha256,
                model, digest, mapping.Id);
            RequireMappingBinding(binding, mapping);
            var payload = JsonSerializer.Serialize(binding, Json);
            var hash = Sha256Hex.Of(payload);
            var jobs = await db.Jobs.Where(j => j.ProjectId == project && j.Kind == BehavioralAdvisoryHandler.JobKind)
                .Take(101).ToListAsync(cancellation);
            if (jobs.Count > 100)
            {
                throw new DomainException(ErrorCode.ProjectSizeLimit);
            }

            var matches = jobs.Where(j => Read(j).MappingApprovalId == mapping.Id).ToArray();
            if (matches.Length > 1)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            if (matches.Length == 1)
            {
                var existing = matches[0];
                if (existing.BindingSha256 != hash.Value || existing.PayloadJson != payload)
                {
                    throw new DomainException(ErrorCode.IdempotencyConflict);
                }

                // One advisory attempt per immutable mapping, including failed/interrupted jobs.
                return (existing.Id, false);
            }

            if (jobs.Count >= 100)
            {
                throw new DomainException(ErrorCode.ProjectSizeLimit);
            }

            if (jobs.Any(j => j.State is JobState.Queued or JobState.Admitted or JobState.Running))
            {
                throw new DomainException(ErrorCode.BuildBusy);
            }

            var job = Job.Create(BehavioralAdvisoryHandler.JobKind, project, payload, hash, 1, clock.GetUtcNow());
            JobTable.Add(db, job);
            await db.SaveChangesAsync(cancellation);
            return (job.Id, true);
        }, cancellation);

    public async Task<BehavioralAdvisoryView> GetAdvisoryAsync(ProjectId project, JobId id, CancellationToken cancellation)
    {
        var snapshot = await TransactionAsync(async db =>
        {
            var job = await FindAdvisoryAsync(db, project, id, cancellation);
            return EmptyView(job, job.State.ToString());
        }, cancellation);
        if (snapshot.JobState != "Succeeded")
        {
            return snapshot;
        }

        try
        {
            return await WithMappingAsync(project, snapshot.MappingApprovalId, async (db, mapping) =>
            {
                var job = await FindAdvisoryAsync(db, project, id, cancellation);
                return await AdvisoryViewAsync(db, project, job, mapping, inspector, defaults, cancellation);
            }, cancellation);
        }
        catch (DomainException)
        {
            return snapshot with { State = "NotCurrent" };
        }
    }

    public async Task<BehavioralAdvisoryView> ResolveAsync(ProjectId project, JobId id, string discrepancySha256,
        string? confirmation, CancellationToken cancellation)
    {
        _ = Sha256Hex.Parse(discrepancySha256);
        if (confirmation != "ACCEPT MATCHED EVIDENCE " + discrepancySha256)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var mappingId = await TransactionAsync(async db =>
            Read(await FindAdvisoryAsync(db, project, id, cancellation)).MappingApprovalId!, cancellation);
        return await WithMappingAsync(project, mappingId, async (db, mapping) =>
        {
            var job = await FindAdvisoryAsync(db, project, id, cancellation);
            var current = await AdvisoryViewAsync(db, project, job, mapping, inspector, defaults, cancellation);
            var criterion = current.Criteria.SingleOrDefault(c => c.Discrepancy?.DiscrepancySha256 == discrepancySha256);
            if (!current.Current || criterion?.Discrepancy is not { } discrepancy)
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            if (criterion.OwnerDecision is null)
            {
                var decision = new StoredDecision(discrepancy, AcceptMatched, DecisionHash(discrepancy));
                ActivityLog.Append(db, ActivityEvent.Create(project, DiscrepancyKind, clock.GetUtcNow(),
                    new ActivityDetails(ActivityActor.HumanOwner, ReferenceType: DiscrepancyReference, ReferenceId: id.Value,
                        SourceSha256: mapping.Binding.SourceSha256, PayloadJson: JsonSerializer.Serialize(decision, Json))));
                await db.SaveChangesAsync(cancellation);
            }

            return await AdvisoryViewAsync(db, project, job, mapping, inspector, defaults, cancellation);
        }, cancellation);
    }

    private static async Task<BehavioralAdvisoryView> AdvisoryViewAsync(AppDbContext db, ProjectId project, Job job,
        BehavioralMappingApprovalView mapping, IBehavioralContractInspector inspector, ModelDefaults defaults,
        CancellationToken cancellation)
    {
        var binding = Read(job);
        RequireMappingBinding(binding, mapping);
        var view = await ViewAsync(db, inspector, defaults, project, job, cancellation);
        if (!view.Current || view.JobState != "Succeeded" || view.Receipts.Count != mapping.Criteria.Count)
        {
            return EmptyView(job, view.State);
        }

        var criteria = view.Receipts.Select(receipt =>
        {
            var match = mapping.Criteria.SingleOrDefault(c => c.CriterionId == receipt.CriterionId)
                ?? throw new DomainException(ErrorCode.SourceChanged);
            var discrepancy = receipt.Verdict == "Addressed" ? null :
                new BehavioralDiscrepancy(mapping.Id, job.Id.Value, job.BindingSha256!, receipt.CriterionId,
                    match.MatchSha256, CanonicalJson.Hash(receipt).Value, receipt.Verdict);
            return new BehavioralAdvisoryCriterion(receipt, match.MatchSha256, discrepancy, null);
        }).ToArray();

        var rows = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == project &&
            e.ReferenceType == DiscrepancyReference && e.ReferenceId == job.Id.Value).Take(65).ToListAsync(cancellation);
        if (rows.Count > criteria.Length)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            StoredDecision stored;
            try
            {
                stored = JsonSerializer.Deserialize<StoredDecision>(row.PayloadJson, Json)
                    ?? throw new DomainException(ErrorCode.SourceChanged);
            }
            catch (JsonException)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            if (row.Kind != DiscrepancyKind || row.Actor != ActivityActor.HumanOwner ||
                row.Origin != ActivityOrigin.HostObservation || row.SourceSha256 != mapping.Binding.SourceSha256 ||
                row.Model is not null || row.CreatedUtc < job.CreatedUtc || stored.Discrepancy is null ||
                stored.Decision != AcceptMatched || stored.DecisionSha256 != DecisionHash(stored.Discrepancy) ||
                row.PayloadJson != JsonSerializer.Serialize(stored, Json) ||
                !seen.Add(stored.Discrepancy.DiscrepancySha256))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var index = Array.FindIndex(criteria, c => c.Discrepancy == stored.Discrepancy);
            if (index < 0)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            criteria[index] = criteria[index] with
            {
                OwnerDecision = new(stored.Discrepancy.DiscrepancySha256, AcceptMatched, row.CreatedUtc),
            };
        }

        var state = criteria.Any(c => c.Discrepancy is not null && c.OwnerDecision is null)
            ? "DiscrepancyPending" : "AdvisoryResolved";
        return new(job.Id.Value, mapping.Id, job.BindingSha256!, view.JobState, state, true, binding.Model,
            binding.ModelDigest, criteria, job.ErrorCode);
    }

    private static string DecisionHash(BehavioralDiscrepancy discrepancy) => CanonicalJson.Hash(new
    {
        Discrepancy = discrepancy,
        Decision = AcceptMatched,
    }).Value;

    private static BehavioralAdvisoryView EmptyView(Job job, string state)
    {
        var binding = Read(job);
        return new(job.Id.Value, binding.MappingApprovalId!, job.BindingSha256!, job.State.ToString(),
            state, false, binding.Model, binding.ModelDigest, [], job.ErrorCode);
    }

    private static BehavioralReviewRequest RequestFor(BehavioralMappingApprovalView mapping) =>
        new(mapping.Binding.RunId, mapping.Binding.SourceSha256, mapping.Binding.LineageSha256,
            mapping.Criteria.Select(c => new BehavioralMapping(c.CriterionId, c.Cases)).ToArray());

    private static void RequireMappingBinding(BehavioralReviewBinding binding, BehavioralMappingApprovalView mapping)
    {
        if (!mapping.MappingApproved || binding.MappingApprovalId != mapping.Id || mapping.Preview is not { } preview ||
            !preview.StaticSequencesMatch || binding.ContractSha256 != mapping.Binding.ContractSha256 ||
            binding.EvaluatorSha256 != mapping.Binding.Driver.EvaluatorSha256 || binding.InputSha256 != preview.InputSha256 ||
            CanonicalJson.Hash(binding.Request) != CanonicalJson.Hash(RequestFor(mapping)))
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }
    }

    private async Task<T> ForReviewJobAsync<T>(ProjectId project, JobId id,
        Func<AppDbContext, Job, BehavioralMappingApprovalView?, Task<T>> action, CancellationToken cancellation)
    {
        var binding = await TransactionAsync(async db => Read(await FindEitherAsync(db, project, id, cancellation)), cancellation);
        if (binding.MappingApprovalId is not { } mappingId)
        {
            return await TransactionAsync(async db => await action(db, await FindAsync(db, project, id, cancellation), null), cancellation);
        }

        return await WithMappingAsync(project, mappingId, async (db, mapping) =>
        {
            var job = await FindAdvisoryAsync(db, project, id, cancellation);
            RequireMappingBinding(Read(job), mapping);
            return await action(db, job, mapping);
        }, cancellation);
    }

    // Never hold a SQLite transaction during metadata subprocess execution. Retain the exact
    // driver lease and pin verifier until the fresh transaction commits; revoke/source changes
    // during inspection are detected by the fresh mapping reconstruction.
    private async Task<T> WithMappingAsync<T>(ProjectId project, string mappingId,
        Func<AppDbContext, BehavioralMappingApprovalView, Task<T>> action, CancellationToken cancellation)
    {
        _ = Sha256Hex.Parse(mappingId);
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        var historical = await EfBehavioralMappingStore.ReadAsync(db, project, mappingId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        if (historical.State != "Approved")
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        using var driver = await drivers.CaptureAsync(db, historical.Binding.Driver.EvaluatorSha256, cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        db.ChangeTracker.Clear();
        var mapping = await EfBehavioralMappingStore.RequireCurrentAsync(db, project, mappingId, driver.Binding, inspector,
            projector, cancellation);
        var result = await action(db, mapping);
        driver.RequireFor(db);
        await transaction.CommitAsync(cancellation);
        return result;
    }

    private static async Task<Job> FindEitherAsync(AppDbContext db, ProjectId project, JobId id, CancellationToken cancellation) =>
        await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == id &&
            (j.Kind == BehavioralReviewHandler.JobKind || j.Kind == BehavioralAdvisoryHandler.JobKind), cancellation)
        ?? throw new DomainException(ErrorCode.NotFound);

    private static async Task<Job> FindAdvisoryAsync(AppDbContext db, ProjectId project, JobId id, CancellationToken cancellation) =>
        await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == id &&
            j.Kind == BehavioralAdvisoryHandler.JobKind, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
}
