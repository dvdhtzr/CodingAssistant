using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Execution;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Exact semantic review receipts; no model text, evaluator code or criterion text is saved in activity.
/// A successful job plus complete accepted QA leases is required. Revocation is append-only.</summary>
internal sealed partial class EfBehavioralReviewStore(IDbContextFactory<AppDbContext> contexts,
    IBehavioralContractInspector inspector, ModelDefaults defaults, TimeProvider clock,
    IBehavioralAssertionProjector projector, IBehavioralDriverEvidenceSource drivers) : IBehavioralReviewStore, IBehavioralAdvisoryStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string ReceiptKind = "BehavioralCriterionReviewed";
    private const string RevokedKind = "BehavioralReviewRevoked";
    private const string ReferenceType = "BehavioralContractReview";
    private sealed record StoredReceipt(string BindingSha256, BehavioralCriterionReceipt Receipt, string ReceiptSha256);

    public Task<(JobId Id, bool Created)> AdmitAsync(ProjectId project, BehavioralReviewRequest request, string model,
        string digest, CancellationToken cancellation) => TransactionAsync(async db =>
        {
            var input = await CaptureAsync(db, inspector, project, request, cancellation);
            if (!ModelName.IsValidLocal(model) || !Sha256Hex.IsValid(digest))
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            var normalized = request with
            {
                Mappings = input.Criteria.Select(c => new BehavioralMapping(c.Id, c.Cases)).ToArray(),
            };
            var binding = new BehavioralReviewBinding(normalized, input.InputSha256, input.ContractSha256,
                input.EvaluatorSha256, model, digest);
            var payload = JsonSerializer.Serialize(binding, Json);
            var hash = Sha256Hex.Of(payload);
            var existing = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project &&
                j.Kind == BehavioralReviewHandler.JobKind && j.BindingSha256 == hash.Value, cancellation);
            if (existing is not null)
            {
                if (existing.PayloadJson != payload)
                {
                    throw new DomainException(ErrorCode.IdempotencyConflict);
                }

                return (existing.Id, false);
            }

            if (await db.Jobs.CountAsync(j => j.ProjectId == project && j.Kind == BehavioralReviewHandler.JobKind,
                cancellation) >= 100)
            {
                throw new DomainException(ErrorCode.ProjectSizeLimit);
            }

            if (await db.Jobs.AnyAsync(j => j.ProjectId == project && j.Kind == BehavioralReviewHandler.JobKind &&
                (j.State == JobState.Queued || j.State == JobState.Admitted || j.State == JobState.Running), cancellation))
            {
                throw new DomainException(ErrorCode.BuildBusy);
            }

            var job = Job.Create(BehavioralReviewHandler.JobKind, project, payload, hash, 1, clock.GetUtcNow());
            JobTable.Add(db, job);
            await db.SaveChangesAsync(cancellation);
            return (job.Id, true);
        }, cancellation);

    public Task<BehavioralReviewWork> RequireAsync(ProjectId project, JobId id, string? hash, CancellationToken cancellation) =>
        ForReviewJobAsync(project, id, (db, job, _) => RequireRunningAsync(db, project, job, hash, cancellation), cancellation);

    public Task CompleteAsync(ProjectId project, JobId id, string? hash, IReadOnlyList<AcceptedAgentReply> replies,
        CancellationToken cancellation) => ForReviewJobAsync(project, id, async (db, job, _) =>
        {
            var work = await RequireRunningAsync(db, project, job, hash, cancellation);
            if (replies.Count != work.Input.Criteria.Count ||
                replies.Select(r => r.LeaseId).Distinct(StringComparer.Ordinal).Count() != replies.Count)
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            for (var i = 0; i < replies.Count; i++)
            {
                var reply = replies[i];
                if (reply.ModelDigest != work.Binding.ModelDigest || reply.ResponseSha256 != Sha256Hex.Of(reply.Text).Value)
                {
                    throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
                }

                var draft = LineageRecheckProtocol.Parse(reply.Text);
                var receipt = new BehavioralCriterionReceipt(work.Input.Criteria[i].Id, draft.Verdict, reply.LeaseId,
                    reply.ResponseSha256, Sha256Hex.Of(draft.Rationale).Value);
                await RequireLeaseAsync(db, project, job, work.Binding, receipt, cancellation);
                var stored = new StoredReceipt(hash!, receipt, CanonicalJson.Hash(receipt).Value);
                ActivityLog.Append(db, ActivityEvent.Create(project, ReceiptKind, clock.GetUtcNow(),
                    new ActivityDetails(ActivityActor.QaEngineer, ReferenceType: ReferenceType, ReferenceId: id.Value,
                        SourceSha256: work.Binding.Request.SourceSha256, Model: work.Binding.Model,
                        PayloadJson: JsonSerializer.Serialize(stored, Json))));
            }

            await db.SaveChangesAsync(cancellation);
            return true;
        }, cancellation);

    public Task<BehavioralReviewView> GetAsync(ProjectId project, JobId id, CancellationToken cancellation) =>
        TransactionAsync(async db => await ViewAsync(db, inspector, defaults, project,
            await FindAsync(db, project, id, cancellation), cancellation), cancellation);

    public Task<ReviewedBehavioralContract> RequireReviewedContractAsync(ProjectId project, string runId, JobId id,
        CancellationToken cancellation) =>
        TransactionAsync(db => RequireReviewedContractAsync(db, inspector, defaults, project, runId, id, cancellation), cancellation);

    internal static async Task<ReviewedBehavioralContract> RequireReviewedContractAsync(AppDbContext db,
        IBehavioralContractInspector inspector, ModelDefaults defaults, ProjectId project, string runId, JobId id,
        CancellationToken cancellation)
    {
        var job = await FindAsync(db, project, id, cancellation);
        var view = await ViewAsync(db, inspector, defaults, project, job, cancellation);
        if (!view.Current || view.State != "Reviewed" || view.Binding.Request.RunId != runId)
        {
            throw new DomainException(ErrorCode.BehavioralContractReviewRequired);
        }

        var input = await RecaptureAsync(db, inspector, project, job, cancellation);
        return new(id.Value, project.Value, runId, input.ContractSha256, input.EvaluatorSha256, input.Contract);
    }

    public Task RevokeAsync(ProjectId project, JobId id, string? confirmation, CancellationToken cancellation) =>
        TransactionAsync(async db =>
        {
            var job = await FindAsync(db, project, id, cancellation);
            var binding = Read(job);
            if (confirmation != "REVOKE BEHAVIOR " + job.BindingSha256)
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            if (!await Events(db, project, id, RevokedKind).AnyAsync(cancellation))
            {
                ActivityLog.Append(db, ActivityEvent.Create(project, RevokedKind, clock.GetUtcNow(),
                    new ActivityDetails(ActivityActor.HumanOwner, ReferenceType: ReferenceType, ReferenceId: id.Value,
                        SourceSha256: binding.Request.SourceSha256,
                        PayloadJson: JsonSerializer.Serialize(new { bindingSha256 = job.BindingSha256 }, Json))));
                await db.SaveChangesAsync(cancellation);
            }

            return true;
        }, cancellation);

    internal static async Task<BehavioralReviewView?> LatestAsync(AppDbContext db, IBehavioralContractInspector inspector,
        ModelDefaults defaults, ProjectId project, string runId, CancellationToken cancellation)
    {
        var jobs = await db.Jobs.Where(j => j.ProjectId == project && j.Kind == BehavioralReviewHandler.JobKind)
            .OrderByDescending(j => j.CreatedUtc).ThenByDescending(j => j.Id).Take(101).ToListAsync(cancellation);
        if (jobs.Count > 100)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        var job = jobs.FirstOrDefault(j => Read(j).Request.RunId == runId);
        return job is null ? null : await ViewAsync(db, inspector, defaults, project, job, cancellation);
    }

    private static async Task<BehavioralReviewView> ViewAsync(AppDbContext db, IBehavioralContractInspector inspector,
        ModelDefaults defaults, ProjectId project, Job job, CancellationToken cancellation)
    {
        var binding = Read(job);
        var state = job.State.ToString();
        var current = false;
        IReadOnlyList<BehavioralCriterionReceipt> receipts = [];
        if (await Events(db, project, job.Id, RevokedKind).AnyAsync(cancellation))
        {
            state = "Revoked";
        }
        else
        {
            try
            {
                var input = await RecaptureAsync(db, inspector, project, job, cancellation);
                if (binding.Model != defaults.ForRole(AgentRole.QaEngineer))
                {
                    throw new DomainException(ErrorCode.LocalModelUnavailable);
                }

                if (job.State == JobState.Succeeded && job.Attempt == 1)
                {
                    var rows = await Events(db, project, job.Id, ReceiptKind).Take(65).ToListAsync(cancellation);
                    var saved = rows.Select(row =>
                    {
                        if (row.Actor != ActivityActor.QaEngineer || row.Model != binding.Model ||
                            row.Origin != ActivityOrigin.HostObservation || row.CreatedUtc < job.CreatedUtc ||
                            row.SourceSha256 != binding.Request.SourceSha256)
                        {
                            throw new DomainException(ErrorCode.SourceChanged);
                        }

                        var receipt = JsonSerializer.Deserialize<StoredReceipt>(row.PayloadJson, Json)
                            ?? throw new DomainException(ErrorCode.SourceChanged);
                        if (receipt.BindingSha256 != job.BindingSha256 ||
                            receipt.ReceiptSha256 != CanonicalJson.Hash(receipt.Receipt).Value)
                        {
                            throw new DomainException(ErrorCode.SourceChanged);
                        }

                        return receipt.Receipt;
                    }).ToArray();
                    if (saved.Length != input.Criteria.Count ||
                        saved.Select(r => r.CriterionId).Distinct(StringComparer.Ordinal).Count() != saved.Length ||
                        saved.Select(r => r.LeaseId).Distinct(StringComparer.Ordinal).Count() != saved.Length ||
                        !saved.Select(r => r.CriterionId).ToHashSet(StringComparer.Ordinal).SetEquals(input.Criteria.Select(c => c.Id)))
                    {
                        throw new DomainException(ErrorCode.SourceChanged);
                    }

                    foreach (var receipt in saved)
                    {
                        await RequireLeaseAsync(db, project, job, binding, receipt, cancellation);
                    }

                    receipts = saved.OrderBy(r => r.CriterionId, StringComparer.Ordinal).ToArray();
                    state = receipts.All(r => r.Verdict == "Addressed") ? "Reviewed" : "CoverageRefused";
                    current = true;
                }
            }
            catch (Exception exception) when (exception is DomainException or JsonException)
            {
                state = "NotCurrent";
            }
        }

        return new(job.Id.Value, job.State.ToString(), state, current, job.BindingSha256!, binding, receipts, job.ErrorCode);
    }

    private async Task<BehavioralReviewWork> RequireRunningAsync(AppDbContext db, ProjectId project, Job job, string? hash,
        CancellationToken cancellation)
    {
        if (job.State != JobState.Running || job.Attempt != 1 || hash != job.BindingSha256 ||
            await Events(db, project, job.Id, RevokedKind).AnyAsync(cancellation) ||
            await Events(db, project, job.Id, ReceiptKind).AnyAsync(cancellation))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var binding = Read(job);
        return new(binding, await RecaptureAsync(db, inspector, project, job, cancellation));
    }

    private static async Task<BehavioralContractInput> CaptureAsync(AppDbContext db, IBehavioralContractInspector inspector,
        ProjectId project, BehavioralReviewRequest request, CancellationToken cancellation)
    {
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, HexId.Require(request.RunId), cancellation);
        return inspector.Capture(source, request);
    }

    private static async Task<BehavioralContractInput> RecaptureAsync(AppDbContext db, IBehavioralContractInspector inspector,
        ProjectId project, Job job, CancellationToken cancellation)
    {
        var binding = Read(job);
        var input = await CaptureAsync(db, inspector, project, binding.Request, cancellation);
        if (input.InputSha256 != binding.InputSha256 || input.ContractSha256 != binding.ContractSha256 ||
            input.EvaluatorSha256 != binding.EvaluatorSha256)
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        return input;
    }

    private static async Task RequireLeaseAsync(AppDbContext db, ProjectId project, Job job, BehavioralReviewBinding binding,
        BehavioralCriterionReceipt receipt, CancellationToken cancellation)
    {
        if (receipt.Verdict is not ("Addressed" or "NotAddressed" or "UnableToDetermine") ||
            !HexId.IsValid(receipt.LeaseId) || !Sha256Hex.IsValid(receipt.ResponseSha256) || !Sha256Hex.IsValid(receipt.RationaleSha256) ||
            !await db.InferenceLeases.AnyAsync(l => l.ProjectId == project && l.Id == receipt.LeaseId && l.Role == AgentRole.QaEngineer &&
                l.ReferenceId == BehavioralReviewHandler.Reference(job.Id, job.BindingSha256!, receipt.CriterionId) &&
                l.SourceSha256 == binding.Request.SourceSha256 && l.Model == binding.Model && l.ModelDigest == binding.ModelDigest &&
                l.ResponseSha256 == receipt.ResponseSha256 && l.State == InferenceLeaseState.ResponseAccepted &&
                l.StartedUtc >= job.CreatedUtc, cancellation))
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }
    }

    private static BehavioralReviewBinding Read(Job job)
    {
        var binding = job.BindingSha256 == Sha256Hex.Of(job.PayloadJson).Value
            ? JsonSerializer.Deserialize<BehavioralReviewBinding>(job.PayloadJson, Json) ?? throw new DomainException(ErrorCode.SourceChanged)
            : throw new DomainException(ErrorCode.SourceChanged);
        if (job.Kind == BehavioralAdvisoryHandler.JobKind ? !Sha256Hex.IsValid(binding.MappingApprovalId) :
            job.Kind != BehavioralReviewHandler.JobKind || binding.MappingApprovalId is not null)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return binding;
    }

    private static IQueryable<ActivityEvent> Events(AppDbContext db, ProjectId project, JobId id, string kind) =>
        db.ActivityEvents.Where(e => e.ProjectId == project && e.Kind == kind && e.ReferenceType == ReferenceType && e.ReferenceId == id.Value);

    private static async Task<Job> FindAsync(AppDbContext db, ProjectId project, JobId id, CancellationToken cancellation) =>
        await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == id && j.Kind == BehavioralReviewHandler.JobKind,
            cancellation) ?? throw new DomainException(ErrorCode.NotFound);

    private async Task<T> TransactionAsync<T>(Func<AppDbContext, Task<T>> action, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var result = await action(db);
        await transaction.CommitAsync(cancellation);
        return result;
    }
}
