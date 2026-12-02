using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Owner of Lead review records. Model calls are never made inside a database transaction.</summary>
internal sealed class EfLeadReviewStore(IDbContextFactory<AppDbContext> contexts) : ILeadReviewStore
{
    public Task<LeadReviewRun> AdmitAsync(ProjectId projectId, StartLeadReviewRequest request, string model,
        string modelDigest, DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var source = await CaptureAsync(context, projectId, HexId.Require(request.RunId), cancellation);
            var binding = Binding(source, model, modelDigest);
            if (request.SourceSha256 != binding.SourceSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            if (await context.LeadReviews.AnyAsync(r => r.ProjectId == projectId && r.State == LeadReviewState.Running, cancellation))
            {
                throw new DomainException(ErrorCode.BuildBusy);
            }

            var job = Job.Create(LeadReviewService.JobKind, projectId,
                JsonSerializer.Serialize(binding, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                Sha256Hex.Parse(binding.Digest()), 1, now);
            var review = LeadReviewRun.Admit(job, binding, now);
            context.Jobs.Add(job);
            context.LeadReviews.Add(review);
            context.ActivityEvents.Add(ActivityEvent.Create(projectId, "JobQueued", now,
                new ActivityDetails(ReferenceType: "Job", ReferenceId: job.Id.Value,
                    PayloadJson: JsonSerializer.Serialize(new { kind = job.Kind, attempt = job.Attempt }))));
            Activity(context, review, "LeadReviewAdmitted", now);
            await context.SaveChangesAsync(cancellation);
            return review;
        }, cancellation);

    public Task<LeadReviewView?> LatestAsync(ProjectId projectId, CancellationToken cancellation) =>
        TransactionAsync<LeadReviewView?>(async context =>
        {
            _ = await EfProjectStore.FindAsync(context, projectId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            var review = await context.LeadReviews.Where(r => r.ProjectId == projectId)
                .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellation);
            return review is null ? null : await ViewAsync(context, review, cancellation);
        }, cancellation);

    public Task<LeadReviewView> GetAsync(ProjectId projectId, JobId id, CancellationToken cancellation) =>
        TransactionAsync(async context => await ViewAsync(context, await FindAsync(context, projectId, id, cancellation), cancellation), cancellation);

    public Task<LeadReviewWork> RequireWorkAsync(ProjectId projectId, JobId id, string? binding, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var review = await FindAsync(context, projectId, id, cancellation);
            var source = await RequireCurrentAsync(context, review, binding, cancellation);
            var project = await EfProjectStore.FindAsync(context, projectId, cancellation)
                ?? throw new DomainException(ErrorCode.NotFound);
            return new LeadReviewWork(review, source.State, project.Objective);
        }, cancellation);

    public async Task CompleteAsync(ProjectId projectId, JobId id, string? binding, IReadOnlyList<LeadReviewCandidate> results,
        DateTimeOffset now, CancellationToken cancellation)
    {
        await TransactionAsync(async context =>
        {
            var review = await FindAsync(context, projectId, id, cancellation);
            var source = await RequireCurrentAsync(context, review, binding, cancellation);
            if (results.Count != source.State.Sources.Count || results.Count is < 1 or > EngineeringLimits.MaxDistinctFiles)
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            var reports = new List<LeadReviewFile>();
            foreach (var candidate in results)
            {
                var reference = LeadReviewHandler.ReferenceFor(id, candidate.Path);
                var lease = await context.InferenceLeases.AsNoTracking().Where(l => l.ProjectId == projectId &&
                    l.Role == AgentRole.LeadSoftwareEngineer && l.ReferenceId == reference &&
                    l.SourceSha256 == review.SourceSha256 && l.Model == review.Model &&
                    l.ModelDigest == review.ModelDigest && l.ResponseSha256 == candidate.Result.ResponseSha256 &&
                    l.State == InferenceLeaseState.ResponseAccepted && l.StartedUtc >= review.CreatedUtc)
                    .Take(2).ToListAsync(cancellation);
                if (lease.Count != 1)
                {
                    throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
                }

                reports.Add(new LeadReviewFile(candidate.Path, candidate.SourceSha256, lease[0].Id,
                    candidate.Result.ResponseSha256, candidate.Result.Assessment));
            }

            review.Complete(reports, source.State.Sources, now);
            foreach (var _ in reports)
            {
                Activity(context, review, "LeadFileReviewed", now);
            }

            Activity(context, review, "LeadReviewCompleted", now);
            await context.SaveChangesAsync(cancellation);
            return true;
        }, cancellation);
    }

    public Task<bool> StopAsync(ProjectId projectId, JobId id, LeadReviewState state, ErrorCode? error,
        DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var review = await FindAsync(context, projectId, id, cancellation);
            if (!review.Stop(state, error, now))
            {
                return false;
            }

            Activity(context, review, state == LeadReviewState.Failed ? "LeadReviewFailed" : "LeadReviewInterrupted", now);
            await context.SaveChangesAsync(cancellation);
            return true;
        }, cancellation);

    public async Task RecoverAsync(DateTimeOffset now, CancellationToken cancellation)
    {
        await TransactionAsync(async context =>
        {
            var reviews = await context.LeadReviews.Where(r => r.State == LeadReviewState.Running).ToListAsync(cancellation);
            foreach (var review in reviews)
            {
                review.Stop(LeadReviewState.Interrupted, ErrorCode.InferenceLeaseInterrupted, now);
                Activity(context, review, "LeadReviewInterrupted", now);
            }

            await context.SaveChangesAsync(cancellation);
            return true;
        }, cancellation);
    }

    private static async Task<VerificationSource> CaptureAsync(AppDbContext context, ProjectId projectId, string runId,
        CancellationToken cancellation)
    {
        var source = await EfEngineeringVerificationReader.ReadAsync(context, projectId, runId, cancellation);
        source.State.RequireBinding();
        if (!source.LatestSource || !source.State.HasReviewableSource || !Sha256Hex.IsValid(source.LineageSha256))
        {
            throw new DomainException(ErrorCode.BuildNotComplete);
        }

        return source;
    }

    private static LeadReviewBinding Binding(VerificationSource source, string model, string digest) =>
        new(source.State.Run.Id, source.State.Run.PlanSha256, source.State.Run.SpecificationSha256,
            source.State.Run.ArchitectureSha256, source.State.SourceFingerprint(), source.LineageSha256!, model, digest);

    private static async Task<VerificationSource> RequireCurrentAsync(AppDbContext context, LeadReviewRun review, string? binding,
        CancellationToken cancellation)
    {
        var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == review.Id && j.ProjectId == review.ProjectId, cancellation);
        if (review.State != LeadReviewState.Running || job is not { State: JobState.Running, Kind: LeadReviewService.JobKind } ||
            binding != review.BindingSha256 || job.BindingSha256 != binding)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var source = await CaptureAsync(context, review.ProjectId, review.RunId, cancellation);
        if (!review.Matches(Binding(source, review.Model, review.ModelDigest)))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return source;
    }

    private static async Task<LeadReviewView> ViewAsync(AppDbContext context, LeadReviewRun review, CancellationToken cancellation)
    {
        var reports = review.Reports();
        var current = false;
        try
        {
            var source = await CaptureAsync(context, review.ProjectId, review.RunId, cancellation);
            current = review.Matches(Binding(source, review.Model, review.ModelDigest));
            if (current && review.State == LeadReviewState.Reviewed)
            {
                current = reports.Count == source.State.Sources.Count;
                foreach (var report in reports)
                {
                    var reference = LeadReviewHandler.ReferenceFor(review.Id, report.Path);
                    current &= source.State.Sources.Any(f => f.Path == report.Path && f.Sha256 == report.SourceSha256) &&
                        await context.InferenceLeases.AnyAsync(l => l.Id == report.LeaseId && l.ProjectId == review.ProjectId &&
                            l.Role == AgentRole.LeadSoftwareEngineer && l.ReferenceId == reference && l.Model == review.Model &&
                            l.SourceSha256 == review.SourceSha256 && l.ModelDigest == review.ModelDigest &&
                            l.ResponseSha256 == report.ResponseSha256 && l.State == InferenceLeaseState.ResponseAccepted, cancellation);
                }
            }
        }
        catch (DomainException)
        {
            // History remains visible, but is not current authority.
        }

        var disposition = review.State != LeadReviewState.Reviewed || !current ? "NotCurrentOrIncomplete" :
            reports.Any(r => r.Assessment.Disposition == "ChangesRequested") ? "ChangesRequested" :
            reports.Any(r => r.Assessment.Disposition == "InsufficientEvidence") ? "InsufficientEvidence" :
            reports.Any(r => r.Assessment.Disposition == "ClarificationRequested") ? "ClarificationRequested" :
            reports.Any(r => r.Assessment.Disposition == "ApprovedWithRecommendations") ? "ApprovedWithRecommendations" : "Approved";
        return new LeadReviewView(review.Id.Value, review.ProjectId.Value, review.RunId, review.Model, review.ModelDigest,
            review.SourceSha256, review.PlanSha256, review.LineageSha256, review.BindingSha256, review.State.ToString(),
            review.ErrorCode, review.CreatedUtc, review.UpdatedUtc, current, disposition, reports);
    }

    private static Task<LeadReviewRun> FindAsync(AppDbContext context, ProjectId projectId, JobId id, CancellationToken cancellation) =>
        FindCoreAsync(context, projectId, id, cancellation);

    private static async Task<LeadReviewRun> FindCoreAsync(AppDbContext context, ProjectId projectId, JobId id, CancellationToken cancellation) =>
        await context.LeadReviews.SingleOrDefaultAsync(r => r.ProjectId == projectId && r.Id == id, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);

    private static void Activity(AppDbContext context, LeadReviewRun review, string kind, DateTimeOffset now) =>
        context.ActivityEvents.Add(ActivityEvent.Create(review.ProjectId, kind, now,
            new ActivityDetails(ActivityActor.LeadSoftwareEngineer, ReferenceType: "LeadReview", ReferenceId: review.Id.Value,
                SourceSha256: review.SourceSha256, Model: review.Model)));

    private async Task<T> TransactionAsync<T>(Func<AppDbContext, Task<T>> action, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var value = await action(context);
        await transaction.CommitAsync(cancellation);
        return value;
    }
}
