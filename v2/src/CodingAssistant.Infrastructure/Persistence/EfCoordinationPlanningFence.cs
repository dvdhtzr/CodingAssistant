using System.Text.Json;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed record CoordinationPlanningReservation(JobId Id, bool Created);
internal sealed record CoordinationPlanningWork(CoordinationGrant Grant, CoordinationIntent Intent, CoordinationPlanningInput Input);
internal sealed record CoordinationArtifactReceipt(int SchemaVersion, string JobId, string IntentSha256,
    string InputSha256, string ArtifactSha256, string LeaseId, string ModelDigest, string ResponseSha256);

/// <summary>Transaction-local reservation and commit-fence primitives. No scheduler, HTTP
/// entry point or model call. The future service adapter must still validate the actual
/// local model pin, use the original agent, and atomically commit the result and receipt.
/// A caller must not schedule a reservation until its owning transaction commits.</summary>
internal static class EfCoordinationPlanningFence
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<CoordinationPlanningReservation?> ReserveAsync(AppDbContext context,
        ProjectId project, string grantId, int revision, string grantSha256, DateTimeOffset now,
        CancellationToken cancellation)
    {
        RequireTransaction(context);
        var grant = await GrantAsync(context, project, grantId, cancellation);
        _ = grant.RequireApproved(revision, grantSha256, now);
        var history = await HistoryAsync(context, grant, cancellation);
        if (history.SingleOrDefault(i => i.State == CoordinationIntentState.Reserved) is { } pending)
        {
            // Lost acknowledgement or duplicate wake-up: retain the exact job, never
            // create or schedule a replacement. Reconciliation remains explicit.
            _ = pending.Binding(grant);
            var job = await JobAsync(context, JobId.Parse(pending.JobId), cancellation);
            var envelope = ReadJob(job);
            RequireBinding(job, grant, pending, envelope);
            return new CoordinationPlanningReservation(job.Id, false);
        }

        await RequireSucceededJobsAsync(context, grant, history, cancellation);
        var selected = await SelectAsync(context, grant, history, now, cancellation);
        if (selected is not { Disposition: CoordinationPlanningDisposition.Ready, Input: { } input })
        {
            return null;
        }

        if (await context.Jobs.AnyAsync(j => j.ProjectId == project &&
            (j.State == JobState.Queued || j.State == JobState.Admitted || j.State == JobState.Running), cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }

        var payload = new CoordinationPlanningJob(grant.Id, grant.Revision, grant.BindingSha256, input);
        var target = Job.Create(CoordinationPlanningJob.JobKind, project, JsonSerializer.Serialize(payload, Json),
            Sha256Hex.Parse(payload.Digest()), 1, now);
        var binding = new CoordinationIntentBinding(1, project.Value, grant.Id, grant.Revision, grant.BindingSha256,
            input.Operation, input.PredecessorSha256, input.Digest(), target.Id.Value,
            CoordinationOperations.Role(input.Operation), input.Model, input.ModelDigest, null);
        CoordinationHistory.RequireAvailable(grant, history, binding, now);
        var intent = CoordinationIntent.Reserve(grant, binding, now);
        context.Jobs.Add(target);
        context.CoordinationIntents.Add(intent);
        context.ActivityEvents.Add(ActivityEvent.Create(project, "JobQueued", now,
            new ActivityDetails(ReferenceType: "Job", ReferenceId: target.Id.Value,
                PayloadJson: JsonSerializer.Serialize(new { kind = target.Kind, attempt = target.Attempt }))));
        return new CoordinationPlanningReservation(target.Id, true);
    }

    /// <summary>Reconstruct the exact ordinary proposal input from current saved state.
    /// The caller uses this both before inference and inside the artifact commit transaction.
    /// It excludes only the exact currently reserved intent, never another unfinished operation.</summary>
    public static async Task<CoordinationPlanningWork> RequireAsync(AppDbContext context, JobContext request,
        bool running, DateTimeOffset now, CancellationToken cancellation)
    {
        RequireTransaction(context);
        var job = await JobAsync(context, request.Id, cancellation);
        if (job.ProjectId is not { } project || request.ProjectId != project || request.Kind != job.Kind ||
            request.Attempt != job.Attempt || request.PayloadJson != job.PayloadJson || request.BindingSha256 != job.BindingSha256 ||
            job.State != (running ? JobState.Running : JobState.Queued) || job.Attempt != (running ? 1 : 0))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var payload = ReadJob(job);
        var grant = await GrantAsync(context, project, payload.GrantId, cancellation);
        _ = grant.RequireApproved(payload.GrantRevision, payload.GrantSha256, now);
        var all = await HistoryAsync(context, grant, cancellation);
        var intent = all.SingleOrDefault(i => i.JobId == job.Id.Value)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        RequireBinding(job, grant, intent, payload);
        if (intent.State != CoordinationIntentState.Reserved)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (running)
        {
            _ = intent.RequireReserved(grant, job.Id.Value, job.Attempt, now);
        }

        var prior = all.Where(i => i.Id != intent.Id).ToArray();
        await RequireSucceededJobsAsync(context, grant, prior, cancellation);
        var selected = await SelectAsync(context, grant, prior, now, cancellation);
        if (selected is not { Disposition: CoordinationPlanningDisposition.Ready, Input: { } input } ||
            input != payload.Input)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        CoordinationHistory.RequireAvailable(grant, prior, intent.Binding(grant), now);
        return new CoordinationPlanningWork(grant, intent, input);
    }

    public static async Task<CoordinationPlanningWork> RequireCommitAsync(AppDbContext context,
        ProjectId project, CoordinationPlanningInvocation invocation, DateTimeOffset now, CancellationToken cancellation)
    {
        if (invocation.Job.ProjectId != project)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var work = await RequireAsync(context, invocation.Job, true, now, cancellation);
        var receipt = invocation.RequireAccepted();
        var input = work.Input;
        if (input != invocation.Input || receipt.ModelDigest != input.ModelDigest ||
            !await context.InferenceLeases.AnyAsync(l => l.Id == receipt.LeaseId && l.ProjectId == project &&
                l.Role == CoordinationOperations.Role(input.Operation) && l.Model == input.Model &&
                l.ReferenceId == invocation.ReferenceId && l.SourceSha256 == input.Digest() &&
                l.ModelDigest == input.ModelDigest && l.ResponseSha256 == receipt.ResponseSha256 &&
                l.State == InferenceLeaseState.ResponseAccepted, cancellation))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return work;
    }

    public static void CompleteArtifact<T>(AppDbContext context, CoordinationPlanningWork work, T artifact,
        CoordinationPlanningInvocation invocation, DateTimeOffset now)
    {
        var input = work.Input;
        // The domain's own commit validates the content and expected revisions. Only
        // a newly added, exact artifact of the expected type can discharge the intent.
        var hash = artifact switch
        {
            Specification s when input.Operation == CoordinationOperation.DraftSpecification &&
                s.ProjectId == work.Grant.ProjectId && s.Version == 1 && s.Model == input.Model &&
                s.Status == SpecificationStatus.Draft && context.Entry(s).State == EntityState.Added => s.Sha256,
            ArchitectureDecision d when input.Operation is CoordinationOperation.RecommendTechnologyStack or CoordinationOperation.RecommendArchitectureStyle &&
                d.ProjectId == work.Grant.ProjectId && d.Topic == input.Topic &&
                d.Revision == input.ExpectedRevision + 1 && d.SpecificationVersion == input.SpecificationVersion &&
                d.SpecificationSha256 == input.SpecificationSha256 && d.Status == ArchitectureDecisionStatus.Proposed &&
                context.Entry(d).State == EntityState.Added => d.ProposalSha256,
            ImplementationPlan p when input.Operation == CoordinationOperation.DraftPlan &&
                p.ProjectId == work.Grant.ProjectId && p.Model == input.Model &&
                p.Revision == input.ExpectedRevision + 1 && p.SpecificationVersion == input.SpecificationVersion &&
                p.SpecificationSha256 == input.SpecificationSha256 && p.ArchitectureSha256 == input.ArchitectureSha256 &&
                p.Status == ImplementationPlanStatus.Proposed && context.Entry(p).State == EntityState.Added => p.PlanSha256,
            _ => throw new DomainException(ErrorCode.DelegationNotAuthorized),
        };
        var accepted = invocation.RequireAccepted();
        work.Intent.Succeed(work.Grant, work.Intent.JobId, 1, hash, now);
        var receipt = new CoordinationArtifactReceipt(1, work.Intent.JobId, work.Intent.BindingSha256,
            input.Digest(), hash, accepted.LeaseId, accepted.ModelDigest, accepted.ResponseSha256);
        context.ActivityEvents.Add(ActivityEvent.Create(work.Grant.ProjectId, "CoordinationArtifactCommitted", now,
            new ActivityDetails(ReferenceType: "CoordinationIntent", ReferenceId: work.Intent.Id,
                SourceSha256: input.Digest(), Model: input.Model, PayloadJson: JsonSerializer.Serialize(receipt, Json))));
    }

    public static async Task RequireReceiptAsync(AppDbContext context, CoordinationGrant grant,
        CoordinationIntent intent, CancellationToken cancellation)
    {
        var binding = intent.Binding(grant);
        if (intent.State != CoordinationIntentState.Succeeded)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var rows = await context.ActivityEvents.Where(e => e.ProjectId == grant.ProjectId &&
            e.Kind == "CoordinationArtifactCommitted" && e.ReferenceType == "CoordinationIntent" &&
            e.ReferenceId == intent.Id).Take(2).ToListAsync(cancellation);
        if (rows.Count != 1)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var row = rows[0];
        var receipt = JsonSerializer.Deserialize<CoordinationArtifactReceipt>(row.PayloadJson, Json)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var reference = "coordination:" + intent.JobId;
        if (row.Actor != ActivityActor.Host || row.Origin != ActivityOrigin.HostObservation ||
            row.CreatedUtc != intent.FinishedUtc || row.Model != binding.Model ||
            row.SourceSha256 != binding.InputSha256 || receipt.SchemaVersion != 1 ||
            receipt.JobId != intent.JobId || receipt.IntentSha256 != intent.BindingSha256 ||
            receipt.InputSha256 != binding.InputSha256 || receipt.ArtifactSha256 != intent.ResultSha256 ||
            receipt.ModelDigest != binding.ModelDigest || !HexId.IsValid(receipt.LeaseId) ||
            !Sha256Hex.IsValid(receipt.ResponseSha256) ||
            !await context.InferenceLeases.AnyAsync(l => l.Id == receipt.LeaseId && l.ProjectId == grant.ProjectId &&
                l.Role == binding.Role && l.Model == binding.Model && l.ReferenceId == reference &&
                l.SourceSha256 == binding.InputSha256 && l.ModelDigest == receipt.ModelDigest &&
                l.ResponseSha256 == receipt.ResponseSha256 && l.State == InferenceLeaseState.ResponseAccepted, cancellation))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    internal static async Task<CoordinationPlanningSelection> SelectAsync(AppDbContext context,
        CoordinationGrant grant, IReadOnlyList<CoordinationIntent> history, DateTimeOffset now, CancellationToken cancellation)
    {
        var project = await context.Projects.SingleOrDefaultAsync(p => p.Id == grant.ProjectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var interview = await EfInterviewStore.LoadAsync(context, project.Id, cancellation);
        var planning = await EfPlanningStore.LoadAsync(context, project.Id, cancellation);
        var runId = await context.EngineeringRuns.Where(r => r.ProjectId == project.Id)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellation);
        return CoordinationPlanning.Select(grant, history, project, interview, planning, runId, now);
    }

    private static Task<List<CoordinationIntent>> HistoryAsync(AppDbContext context, CoordinationGrant grant,
        CancellationToken cancellation) => context.CoordinationIntents
            .Where(i => i.ProjectId == grant.ProjectId && i.GrantId == grant.Id).ToListAsync(cancellation);

    private static async Task<CoordinationGrant> GrantAsync(AppDbContext context, ProjectId project,
        string id, CancellationToken cancellation)
    {
        _ = HexId.Require(id);
        return await context.CoordinationGrants.SingleOrDefaultAsync(g => g.ProjectId == project && g.Id == id, cancellation)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
    }

    private static async Task<Job> JobAsync(AppDbContext context, JobId id, CancellationToken cancellation) =>
        await context.Jobs.SingleOrDefaultAsync(j => j.Id == id, cancellation)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);

    private static CoordinationPlanningJob ReadJob(Job job)
    {
        var payload = JsonSerializer.Deserialize<CoordinationPlanningJob>(job.PayloadJson, Json)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        if (job.Kind != CoordinationPlanningJob.JobKind || job.MaxAttempts != 1 ||
            job.BindingSha256 != payload.Digest())
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return payload;
    }

    private static void RequireBinding(Job job, CoordinationGrant grant, CoordinationIntent intent, CoordinationPlanningJob payload)
    {
        var binding = intent.Binding(grant);
        if (job.ProjectId != grant.ProjectId || job.Id.Value != intent.JobId || payload.GrantId != grant.Id ||
            payload.GrantRevision != grant.Revision || payload.GrantSha256 != grant.BindingSha256 ||
            binding.Operation != payload.Input.Operation || binding.PredecessorSha256 != payload.Input.PredecessorSha256 ||
            binding.InputSha256 != payload.Input.Digest() || binding.Model != payload.Input.Model ||
            binding.ModelDigest != payload.Input.ModelDigest)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    private static async Task RequireSucceededJobsAsync(AppDbContext context, CoordinationGrant grant,
        IReadOnlyList<CoordinationIntent> history, CancellationToken cancellation)
    {
        CoordinationHistory.RequireNoPending(grant, history);
        foreach (var intent in history)
        {
            var job = await JobAsync(context, JobId.Parse(intent.JobId), cancellation);
            RequireBinding(job, grant, intent, ReadJob(job));
            if (job.State != JobState.Succeeded || job.Attempt != 1)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            await RequireReceiptAsync(context, grant, intent, cancellation);
        }
    }

    private static void RequireTransaction(AppDbContext context)
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }
    }
}
