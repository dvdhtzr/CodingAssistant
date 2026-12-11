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
internal sealed partial class EfLeadReviewStore(IDbContextFactory<AppDbContext> contexts) : ILeadReviewStore
{
    public Task<LeadReviewRun> AdmitAsync(ProjectId projectId, StartLeadReviewRequest request, string model,
        string modelDigest, DateTimeOffset now, CancellationToken cancellation, AgentRole role = AgentRole.LeadSoftwareEngineer) =>
        TransactionAsync(async context =>
        {
            var source = await CaptureAsync(context, projectId, HexId.Require(request.RunId), cancellation);
            var binding = Binding(source, model, modelDigest);
            if (request.SourceSha256 != binding.SourceSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var review = await AddReviewAsync(context, projectId, binding, role, now, cancellation);
            await context.SaveChangesAsync(cancellation);
            return review;
        }, cancellation);

    internal static async Task<LeadReviewRun> AddReviewAsync(AppDbContext context, ProjectId projectId,
        LeadReviewBinding binding, AgentRole role, DateTimeOffset now, CancellationToken cancellation)
    {
        if (await context.LeadReviews.AnyAsync(r => r.ProjectId == projectId && r.State == LeadReviewState.Running, cancellation))
        {
            throw new DomainException(ErrorCode.BuildBusy);
        }

        var job = Job.Create(SourceReviewRoles.JobKind(role), projectId,
            JsonSerializer.Serialize(binding, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            Sha256Hex.Parse(binding.Digest(role)), 1, now);
        var review = LeadReviewRun.Admit(job, binding, now, role);
        context.Jobs.Add(job);
        context.LeadReviews.Add(review);
        context.ActivityEvents.Add(ActivityEvent.Create(projectId, "JobQueued", now,
            new ActivityDetails(ReferenceType: "Job", ReferenceId: job.Id.Value,
                PayloadJson: JsonSerializer.Serialize(new { kind = job.Kind, attempt = job.Attempt }))));
        Activity(context, review, role, "ReviewAdmitted", now);
        return review;
    }

    public Task<LeadReviewView?> LatestAsync(ProjectId projectId, CancellationToken cancellation) =>
        LatestCoreAsync(projectId, AgentRole.LeadSoftwareEngineer, LeadViewAsync, cancellation);

    public Task<QaReviewView?> LatestQaAsync(ProjectId projectId, CancellationToken cancellation) =>
        LatestCoreAsync(projectId, AgentRole.QaEngineer, QaViewAsync, cancellation);

    private Task<T?> LatestCoreAsync<T>(ProjectId projectId, AgentRole role,
        Func<AppDbContext, LeadReviewRun, CancellationToken, Task<T>> view, CancellationToken cancellation) where T : class =>
        TransactionAsync<T?>(async context =>
        {
            _ = await EfProjectStore.FindAsync(context, projectId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            var review = await ForRole(context, projectId, role)
                .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellation);
            return review is null ? null : await view(context, review, cancellation);
        }, cancellation);

    public Task<LeadReviewView> GetAsync(ProjectId projectId, JobId id, CancellationToken cancellation) =>
        TransactionAsync(async context => await LeadViewAsync(context,
            await FindAsync(context, projectId, id, AgentRole.LeadSoftwareEngineer, cancellation), cancellation), cancellation);

    public Task<QaReviewView> GetQaAsync(ProjectId projectId, JobId id, CancellationToken cancellation) =>
        TransactionAsync(async context => await QaViewAsync(context,
            await FindAsync(context, projectId, id, AgentRole.QaEngineer, cancellation), cancellation), cancellation);

    public Task<LeadReviewWork> RequireWorkAsync(ProjectId projectId, JobId id, string? binding, CancellationToken cancellation,
        AgentRole role = AgentRole.LeadSoftwareEngineer) =>
        TransactionAsync(async context =>
        {
            var review = await FindAsync(context, projectId, id, role, cancellation);
            var source = await RequireCurrentAsync(context, review, binding, role, cancellation);
            var project = await EfProjectStore.FindAsync(context, projectId, cancellation)
                ?? throw new DomainException(ErrorCode.NotFound);
            return new LeadReviewWork(review, source.State, project.Objective);
        }, cancellation);

    public Task CompleteAsync(ProjectId projectId, JobId id, string? binding, IReadOnlyList<LeadReviewCandidate> results,
        DateTimeOffset now, CancellationToken cancellation) =>
        CompleteCoreAsync<LeadFileAssessment, LeadReviewFile>(projectId, id, binding, AgentRole.LeadSoftwareEngineer,
            results.Select(c => new Candidate<LeadFileAssessment>(c.Path, c.SourceSha256, c.Result.ResponseSha256, c.Result.Assessment)).ToArray(),
            (c, lease) => new LeadReviewFile(c.Path, c.SourceSha256, lease, c.ResponseSha256, c.Assessment),
            (review, reports, source) => review.Complete(reports, source.Sources, now), now, cancellation);

    public Task CompleteQaAsync(ProjectId projectId, JobId id, string? binding, IReadOnlyList<QaReviewCandidate> results,
        DateTimeOffset now, CancellationToken cancellation) =>
        CompleteCoreAsync<QaFileAssessment, QaReviewFile>(projectId, id, binding, AgentRole.QaEngineer,
            results.Select(c => new Candidate<QaFileAssessment>(c.Path, c.SourceSha256, c.Result.ResponseSha256, c.Result.Assessment)).ToArray(),
            (c, lease) => new QaReviewFile(c.Path, c.SourceSha256, lease, c.ResponseSha256, c.Assessment),
            (review, reports, source) => review.CompleteQa(reports, source, now), now, cancellation);

    private sealed record Candidate<T>(string Path, string SourceSha256, string ResponseSha256, T Assessment);

    private async Task CompleteCoreAsync<T, TReport>(ProjectId projectId, JobId id, string? binding, AgentRole role,
        IReadOnlyList<Candidate<T>> results, Func<Candidate<T>, string, TReport> makeReport,
        Action<LeadReviewRun, IReadOnlyList<TReport>, EngineeringRunState> complete,
        DateTimeOffset now, CancellationToken cancellation) where TReport : ISourceReviewFile
    {
        await TransactionAsync(async context =>
        {
            var review = await FindAsync(context, projectId, id, role, cancellation);
            var source = await RequireCurrentAsync(context, review, binding, role, cancellation);
            if (results.Count != source.State.Sources.Count || results.Count is < 1 or > EngineeringLimits.MaxDistinctFiles)
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            var reports = new List<TReport>();
            foreach (var candidate in results)
            {
                var reference = LeadReviewHandler.ReferenceFor(id, candidate.Path, role);
                var lease = await context.InferenceLeases.AsNoTracking().Where(l => l.ProjectId == projectId &&
                    l.Role == role && l.ReferenceId == reference &&
                    l.SourceSha256 == review.SourceSha256 && l.Model == review.Model &&
                    l.ModelDigest == review.ModelDigest && l.ResponseSha256 == candidate.ResponseSha256 &&
                    l.State == InferenceLeaseState.ResponseAccepted && l.StartedUtc >= review.CreatedUtc)
                    .Take(2).ToListAsync(cancellation);
                if (lease.Count != 1)
                {
                    throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
                }

                reports.Add(makeReport(candidate, lease[0].Id));
            }

            complete(review, reports, source.State);
            foreach (var _ in reports)
            {
                Activity(context, review, role, "FileReviewed", now);
            }

            Activity(context, review, role, "ReviewCompleted", now);
            await context.SaveChangesAsync(cancellation);
            return true;
        }, cancellation);
    }

    public Task<bool> StopAsync(ProjectId projectId, JobId id, LeadReviewState state, ErrorCode? error,
        DateTimeOffset now, CancellationToken cancellation, AgentRole role = AgentRole.LeadSoftwareEngineer) =>
        TransactionAsync(async context =>
        {
            var review = await FindAsync(context, projectId, id, role, cancellation);
            if (!review.Stop(state, error, now))
            {
                return false;
            }

            Activity(context, review, role, state switch
            {
                LeadReviewState.Failed => "ReviewFailed",
                LeadReviewState.Cancelled => "ReviewCancelled",
                _ => "ReviewInterrupted",
            }, now);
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
                var job = await context.Jobs.SingleAsync(j => j.Id == review.Id && j.ProjectId == review.ProjectId, cancellation);
                var role = SourceReviewRoles.FromJobKind(job.Kind);
                review.Stop(LeadReviewState.Interrupted, ErrorCode.InferenceLeaseInterrupted, now);
                Activity(context, review, role, "ReviewInterrupted", now);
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

    internal static LeadReviewBinding Binding(VerificationSource source, string model, string digest) =>
        new(source.State.Run.Id, source.State.Run.PlanSha256, source.State.Run.SpecificationSha256,
            source.State.Run.ArchitectureSha256, source.State.SourceFingerprint(), source.LineageSha256!, model, digest);

    private static async Task<VerificationSource> RequireCurrentAsync(AppDbContext context, LeadReviewRun review, string? binding,
        AgentRole role, CancellationToken cancellation)
    {
        var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == review.Id && j.ProjectId == review.ProjectId, cancellation);
        if (review.State != LeadReviewState.Running || job is not { State: JobState.Running } || job.Kind != SourceReviewRoles.JobKind(role) ||
            binding != review.BindingSha256 || job.BindingSha256 != binding)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var source = await CaptureAsync(context, review.ProjectId, review.RunId, cancellation);
        var persisted = DelegatedReviewEvidence.ReadReviewBinding(job, role);
        if (persisted.DelegatedOrigin is { } origin &&
            await DelegatedReviewEvidence.CaptureAsync(context, review.ProjectId, origin.SessionId,
                JobId.Parse(origin.DecisionJobId), cancellation) != origin)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (persisted.LineageOrigin is { } lineage)
        {
            if (job.Attempt != 1 || job.MaxAttempts != 1)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            await EfLineageChildReviewStore.RequireAsync(context, lineage, cancellation);
        }

        if (persisted.KnowledgeGrant is { } grant)
        {
            await EfKnowledgeJobAdmission.RequireAsync(context, job, review.RunId, grant, DateTimeOffset.UtcNow, cancellation);
        }

        if (!review.Matches(Binding(source, review.Model, review.ModelDigest) with
        { DelegatedOrigin = persisted.DelegatedOrigin, LineageOrigin = persisted.LineageOrigin, KnowledgeGrant = persisted.KnowledgeGrant }, role))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return source;
    }

    private static async Task<LeadReviewView> LeadViewAsync(AppDbContext context, LeadReviewRun review, CancellationToken cancellation)
    {
        var reports = review.Reports();
        var current = await CurrentAsync(context, review, AgentRole.LeadSoftwareEngineer, reports, cancellation);
        var disposition = review.State != LeadReviewState.Reviewed || !current ? "NotCurrentOrIncomplete" :
            reports.Any(r => r.Assessment.Disposition == "ChangesRequested") ? "ChangesRequested" :
            reports.Any(r => r.Assessment.Disposition == "InsufficientEvidence") ? "InsufficientEvidence" :
            reports.Any(r => r.Assessment.Disposition == "ClarificationRequested") ? "ClarificationRequested" :
            reports.Any(r => r.Assessment.Disposition == "ApprovedWithRecommendations") ? "ApprovedWithRecommendations" : "Approved";
        return new LeadReviewView(review.Id.Value, review.ProjectId.Value, review.RunId, review.Model, review.ModelDigest,
            review.SourceSha256, review.PlanSha256, review.LineageSha256, review.BindingSha256, review.State.ToString(),
            review.ErrorCode, review.CreatedUtc, review.UpdatedUtc, current, disposition, reports);
    }

    private static async Task<QaReviewView> QaViewAsync(AppDbContext context, LeadReviewRun review, CancellationToken cancellation)
    {
        var reports = review.QaReports();
        var current = await CurrentAsync(context, review, AgentRole.QaEngineer, reports, cancellation);
        var disposition = review.State != LeadReviewState.Reviewed || !current ? "NotCurrentOrIncomplete" :
            reports.SelectMany(r => r.Assessment.Findings).Any(f => f.Severity is "Critical" or "Major") ? "StaticConcerns" :
            reports.Any(r => r.Assessment.Findings.Count > 0) ? "StaticRecommendations" : "NoStaticConcerns";
        IReadOnlyList<QaCriterionCoverage> criteria = [];
        if (current && review.State == LeadReviewState.Reviewed)
        {
            var source = await CaptureAsync(context, review.ProjectId, review.RunId, cancellation);
            criteria = QaAcceptanceProjection.Build(source.State.Planning.LatestPlan!, reports);
        }

        return new QaReviewView(review.Id.Value, review.ProjectId.Value, review.RunId, review.Model, review.ModelDigest,
            review.SourceSha256, review.PlanSha256, review.LineageSha256, review.BindingSha256, review.State.ToString(),
            review.ErrorCode, review.CreatedUtc, review.UpdatedUtc, current, disposition, reports, criteria);
    }

    internal static async Task<bool> CurrentAsync<T>(AppDbContext context, LeadReviewRun review, AgentRole role,
        IReadOnlyList<T> reports, CancellationToken cancellation, VerificationSource? captured = null,
        bool pinnedParent = false) where T : ISourceReviewFile
    {
        try
        {
            // A pinned parent is the reviewed source of a repair whose own child is now the latest run. Only that one
            // latest-run requirement is relaxed; the exact lineage, binding and leases are still required.
            var source = captured ?? await CaptureAsync(context, review.ProjectId, review.RunId, cancellation);
            source.State.RequireBinding();
            if (source.State.Run.ProjectId != review.ProjectId || source.State.Run.Id != review.RunId ||
                (!source.LatestSource && !pinnedParent) || !source.State.HasReviewableSource ||
                !Sha256Hex.IsValid(source.LineageSha256))
            {
                return false;
            }

            var job = await context.Jobs.SingleAsync(j => j.Id == review.Id && j.ProjectId == review.ProjectId, cancellation);
            var persisted = DelegatedReviewEvidence.ReadReviewBinding(job, role);
            if (persisted.LineageOrigin is { } lineage)
            {
                if (pinnedParent)
                {
                    await EfLineageChildReviewStore.RequireHistoricalAsync(context, lineage, cancellation);
                }
                else
                {
                    await EfLineageChildReviewStore.RequireAsync(context, lineage, cancellation);
                }
            }

            var current = review.Matches(Binding(source, review.Model, review.ModelDigest) with
            { DelegatedOrigin = persisted.DelegatedOrigin, LineageOrigin = persisted.LineageOrigin, KnowledgeGrant = persisted.KnowledgeGrant }, role) &&
                job.Kind == SourceReviewRoles.JobKind(role) && job.BindingSha256 == review.BindingSha256;
            if (current && review.State == LeadReviewState.Reviewed)
            {
                current = reports.Count == source.State.Sources.Count &&
                    reports.Select(r => r.Path).Distinct(StringComparer.Ordinal).Count() == reports.Count &&
                    reports.Select(r => r.LeaseId).Distinct(StringComparer.Ordinal).Count() == reports.Count;
                foreach (var report in reports)
                {
                    var reference = LeadReviewHandler.ReferenceFor(review.Id, report.Path, role);
                    current &= source.State.Sources.Any(f => f.Path == report.Path && f.Sha256 == report.SourceSha256) &&
                        await context.InferenceLeases.AnyAsync(l => l.Id == report.LeaseId && l.ProjectId == review.ProjectId &&
                            l.Role == role && l.ReferenceId == reference && l.Model == review.Model &&
                            l.SourceSha256 == review.SourceSha256 && l.ModelDigest == review.ModelDigest &&
                            l.ResponseSha256 == report.ResponseSha256 && l.State == InferenceLeaseState.ResponseAccepted, cancellation);
                }
            }

            return current;
        }
        catch (DomainException)
        {
            // History remains visible, but is not current authority.
            return false;
        }
    }

    internal static IQueryable<LeadReviewRun> ForRole(AppDbContext context, ProjectId projectId, AgentRole role)
    {
        var kind = SourceReviewRoles.JobKind(role);
        return context.LeadReviews.Where(r => r.ProjectId == projectId &&
            context.Jobs.Any(j => j.Id == r.Id && j.ProjectId == projectId && j.Kind == kind));
    }

    internal static async Task<LeadReviewRun> FindAsync(AppDbContext context, ProjectId projectId, JobId id, AgentRole role,
        CancellationToken cancellation) =>
        await ForRole(context, projectId, role).SingleOrDefaultAsync(r => r.Id == id, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);

    private static void Activity(AppDbContext context, LeadReviewRun review, AgentRole role, string suffix, DateTimeOffset now)
    {
        var prefix = SourceReviewRoles.Prefix(role);
        context.ActivityEvents.Add(ActivityEvent.Create(review.ProjectId, prefix + suffix, now,
            new ActivityDetails(ActivityActors.From(role), ReferenceType: prefix + "Review", ReferenceId: review.Id.Value,
                SourceSha256: review.SourceSha256, Model: review.Model)));
    }

    private async Task<T> TransactionAsync<T>(Func<AppDbContext, Task<T>> action, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var value = await action(context);
        await transaction.CommitAsync(cancellation);
        return value;
    }
}
