using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Standalone recheck is evidence only. Uses immutable job payload and metadata-only activity receipt,
/// with the accepted inference lease and durable job success independently required at readback.</summary>
internal sealed class EfIssueVerificationStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock) : IIssueVerificationStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string ReceiptKind = "IssueStaticRecheckRecorded";
    private const string ReferenceType = "IssueVerification";

    private sealed record StoredReceipt(string BindingSha256, IssueVerificationReceipt Receipt, string ReceiptSha256);

    public Task<(JobId Id, bool Created)> AdmitAsync(ProjectId project, VerifyIssueRequest request, AgentRole role,
        string model, string digest, CancellationToken cancellation) => TransactionAsync(async db =>
        {
            var work = await CaptureAsync(db, project, request, role, model, digest, cancellation);
            var payload = JsonSerializer.Serialize(work.Binding, Json);
            var hash = Sha256Hex.Of(payload);
            var existing = await db.Jobs.Where(j => j.ProjectId == project && j.Kind == IssueVerificationHandler.JobKind &&
                j.BindingSha256 == hash.Value).SingleOrDefaultAsync(cancellation);
            if (existing is not null)
            {
                if (existing.PayloadJson != payload)
                {
                    throw new DomainException(ErrorCode.IdempotencyConflict);
                }

                return (existing.Id, false);
            }

            if (await db.Jobs.CountAsync(j => j.ProjectId == project && j.Kind == IssueVerificationHandler.JobKind, cancellation) >= 200)
            {
                throw new DomainException(ErrorCode.ProjectSizeLimit);
            }

            var job = Job.Create(IssueVerificationHandler.JobKind, project, payload, hash, 1, clock.GetUtcNow());
            JobTable.Add(db, job);
            await db.SaveChangesAsync(cancellation);
            return (job.Id, true);
        }, cancellation);

    public Task<IssueVerificationWork> RequireAsync(ProjectId project, JobId id, string? binding, CancellationToken cancellation) =>
        TransactionAsync(async db =>
        {
            var job = await FindAsync(db, project, id, cancellation);
            return await RequireRunningAsync(db, project, job, binding, cancellation);
        }, cancellation);

    public Task CompleteAsync(ProjectId project, JobId id, string? binding, AcceptedAgentReply? reply,
        CancellationToken cancellation) => TransactionAsync(async db =>
        {
            var job = await FindAsync(db, project, id, cancellation);
            var work = await RequireRunningAsync(db, project, job, binding, cancellation);
            IssueVerificationReceipt receipt;
            if (work.Binding.Gate == RepairRecheckGate.Passed)
            {
                if (reply is null || reply.ModelDigest != work.Binding.ModelDigest ||
                    Sha256Hex.Of(reply.Text).Value != reply.ResponseSha256)
                {
                    throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
                }

                var draft = LineageRecheckProtocol.Parse(reply.Text);
                receipt = new(work.Binding.Gate, draft.Verdict, reply.LeaseId, reply.ResponseSha256, Sha256Hex.Of(draft.Rationale).Value);
            }
            else
            {
                if (reply is not null)
                {
                    throw new DomainException(ErrorCode.InvalidState);
                }

                receipt = new(work.Binding.Gate, "NotAddressed", null, null, null);
            }

            await RequireReceiptAsync(db, project, job, work.Binding, receipt, cancellation);
            var stored = new StoredReceipt(binding!, receipt, CanonicalJson.Hash(receipt).Value);
            ActivityLog.Append(db, ActivityEvent.Create(project, ReceiptKind, clock.GetUtcNow(),
                new ActivityDetails(ActivityActors.From(work.Binding.Role), ReferenceType: ReferenceType,
                    ReferenceId: id.Value, SourceSha256: work.Binding.Request.CandidateSourceSha256,
                    Model: work.Binding.Model, PayloadJson: JsonSerializer.Serialize(stored, Json))));
            await db.SaveChangesAsync(cancellation);
            return true;
        }, cancellation);

    public Task<IssueVerificationView> GetAsync(ProjectId project, JobId id, CancellationToken cancellation) =>
        TransactionAsync(async db =>
        {
            var job = await FindAsync(db, project, id, cancellation);
            var binding = Read(job);
            var current = false;
            IssueVerificationReceipt? receipt = null;
            try
            {
                _ = await RecaptureAsync(db, project, job, cancellation);
                if (job.State == JobState.Succeeded && job.Attempt == 1)
                {
                    var rows = await Receipts(db, project, id).Take(2).ToListAsync(cancellation);
                    if (rows.Count != 1 || rows[0].Actor != ActivityActors.From(binding.Role) ||
                        rows[0].SourceSha256 != binding.Request.CandidateSourceSha256 || rows[0].Model != binding.Model)
                    {
                        throw new DomainException(ErrorCode.SourceChanged);
                    }

                    var saved = JsonSerializer.Deserialize<StoredReceipt>(rows[0].PayloadJson, Json)
                        ?? throw new DomainException(ErrorCode.SourceChanged);
                    if (saved.BindingSha256 != job.BindingSha256 || saved.ReceiptSha256 != CanonicalJson.Hash(saved.Receipt).Value)
                    {
                        throw new DomainException(ErrorCode.SourceChanged);
                    }

                    await RequireReceiptAsync(db, project, job, binding, saved.Receipt, cancellation);
                    receipt = saved.Receipt;
                }

                current = job.State is JobState.Queued or JobState.Admitted or JobState.Running || receipt is not null;
            }
            catch (DomainException)
            {
                // Interrupted, stale or damaged evidence is never a positive verdict.
            }

            return new IssueVerificationView(id.Value, binding, job.State.ToString(), current, receipt, job.ErrorCode);
        }, cancellation);

    private static async Task<IssueVerificationWork> CaptureAsync(AppDbContext db, ProjectId project, VerifyIssueRequest request,
        AgentRole role, string model, string digest, CancellationToken cancellation)
    {
        var originalId = HexId.Require(request.OriginalRunId);
        var candidateId = HexId.Require(request.CandidateRunId);
        var original = await EfEngineeringVerificationReader.ReadAsync(db, project, originalId, cancellation);
        var candidate = await EfEngineeringVerificationReader.ReadAsync(db, project, candidateId, cancellation);
        original.State.RequireBinding();
        candidate.State.RequireBinding();
        if (originalId == candidateId || !candidate.LatestSource || !original.State.HasReviewableSource ||
            !candidate.State.HasReviewableSource || !Sha256Hex.IsValid(original.LineageSha256) ||
            candidate.LineageSha256 != request.CandidateLineageSha256 || !Sha256Hex.IsValid(candidate.LineageSha256) ||
            candidate.State.SourceFingerprint() != request.CandidateSourceSha256 ||
            original.State.Run.PlanSha256 != candidate.State.Run.PlanSha256 ||
            !ModelName.IsValidLocal(model) || !Sha256Hex.IsValid(digest))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var page = await EfRepairProposalStore.IssuesForRunAsync(db, project, originalId, cancellation);
        var issue = page.Issues.SingleOrDefault(e => e.Issue.Id == request.IssueId)?.Issue
            ?? throw new DomainException(ErrorCode.NotFound);
        if (issue.Finding.Origin != role.ToString() || issue.References.Count == 0 ||
            IssueDispositionState.ReferencesDigest(issue) != request.ReferencesSha256 ||
            !original.State.Sources.Any(f => f.Path == issue.Finding.Path && f.Sha256 == issue.Finding.FileSha256 &&
                !string.IsNullOrWhiteSpace(issue.Finding.SourceExcerpt) && f.Content.Contains(issue.Finding.SourceExcerpt!, StringComparison.Ordinal)))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        foreach (var reference in issue.References)
        {
            var review = await EfLeadReviewStore.FindAsync(db, project, JobId.Parse(reference.ReviewId), role, cancellation);
            if (review.State != LeadReviewState.Reviewed ||
                !await db.Jobs.AnyAsync(j => j.Id == review.Id && j.ProjectId == project && j.State == JobState.Succeeded, cancellation) ||
                !(role == AgentRole.QaEngineer
                    ? await EfLeadReviewStore.CurrentAsync(db, review, role, review.QaReports(), cancellation, original, pinnedParent: true)
                    : await EfLeadReviewStore.CurrentAsync(db, review, role, review.Reports(), cancellation, original, pinnedParent: true)))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }

        var gate = RepairRecheckGate.Evaluate(issue.Finding, candidate.State.Sources, [issue.Finding.Path]);
        return new(new(request, role, model, digest, original.State.SourceFingerprint(), original.LineageSha256!,
            original.State.Run.PlanSha256, gate), issue.Finding, candidate.State.Sources);
    }

    private static async Task<IssueVerificationWork> RecaptureAsync(AppDbContext db, ProjectId project, Job job, CancellationToken cancellation)
    {
        var binding = Read(job);
        var current = await CaptureAsync(db, project, binding.Request, binding.Role, binding.Model, binding.ModelDigest, cancellation);
        if (JsonSerializer.Serialize(current.Binding, Json) != job.PayloadJson)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return current;
    }

    private static async Task<IssueVerificationWork> RequireRunningAsync(AppDbContext db, ProjectId project, Job job,
        string? binding, CancellationToken cancellation)
    {
        if (job.State != JobState.Running || job.Attempt != 1 || binding != job.BindingSha256 ||
            await Receipts(db, project, job.Id).AnyAsync(cancellation))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        return await RecaptureAsync(db, project, job, cancellation);
    }

    private static async Task RequireReceiptAsync(AppDbContext db, ProjectId project, Job job, IssueVerificationBinding binding,
        IssueVerificationReceipt receipt, CancellationToken cancellation)
    {
        if (receipt.Gate != binding.Gate)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (binding.Gate != RepairRecheckGate.Passed)
        {
            if (receipt.Verdict != "NotAddressed" || receipt.LeaseId is not null || receipt.ResponseSha256 is not null ||
                receipt.RationaleSha256 is not null)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return;
        }

        if (receipt.Verdict is not ("Addressed" or "NotAddressed" or "UnableToDetermine") ||
            !HexId.IsValid(receipt.LeaseId) || !Sha256Hex.IsValid(receipt.ResponseSha256) || !Sha256Hex.IsValid(receipt.RationaleSha256) ||
            !await db.InferenceLeases.AnyAsync(l => l.ProjectId == project && l.Id == receipt.LeaseId && l.Role == binding.Role &&
                l.ReferenceId == IssueVerificationHandler.Reference(job.Id, job.BindingSha256!) &&
                l.SourceSha256 == binding.Request.CandidateSourceSha256 && l.Model == binding.Model && l.ModelDigest == binding.ModelDigest &&
                l.ResponseSha256 == receipt.ResponseSha256 && l.State == InferenceLeaseState.ResponseAccepted &&
                l.StartedUtc >= job.CreatedUtc, cancellation))
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }
    }

    private static IssueVerificationBinding Read(Job job) =>
        job.BindingSha256 == Sha256Hex.Of(job.PayloadJson).Value
            ? JsonSerializer.Deserialize<IssueVerificationBinding>(job.PayloadJson, Json) ?? throw new DomainException(ErrorCode.SourceChanged)
            : throw new DomainException(ErrorCode.SourceChanged);

    private static IQueryable<ActivityEvent> Receipts(AppDbContext db, ProjectId project, JobId id) =>
        db.ActivityEvents.Where(e => e.ProjectId == project && e.Kind == ReceiptKind && e.ReferenceType == ReferenceType && e.ReferenceId == id.Value);

    private static async Task<Job> FindAsync(AppDbContext db, ProjectId project, JobId id, CancellationToken cancellation) =>
        await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == id && j.Kind == IssueVerificationHandler.JobKind,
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
