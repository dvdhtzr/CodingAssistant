using System.Text.Json;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfRepairProposalStore
{
    private static readonly JsonSerializerOptions CoordinationJson = new(JsonSerializerDefaults.Web);

    private sealed record ProposalTarget(AgentRole Role, CoordinationRepairJob Payload, RepairProposal Proposal);

    private sealed record Preparation(CoordinationGrant Grant, List<CoordinationIntent> History,
        string SourceSha256, string QaResultSha256, IReadOnlyList<ProposalTarget> Targets);

    private sealed record ProposalReceipt(int SchemaVersion, string GrantSha256, string IntentSha256,
        string JobId, string InputSha256, string ProposalId, string ProposalSha256, string ReviewId);

    public Task<CoordinationRepairReservation> ReserveNextAsync(ProjectId project, string grantId, int revision,
        string grantSha256, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(context => ReserveNextCoreAsync(context, project, grantId, revision, grantSha256, pins, now,
            cancellation), cancellation);

    internal static async Task<CoordinationRepairReservation> ReserveNextCoreAsync(AppDbContext context, ProjectId project,
        string grantId, int revision, string grantSha256, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now,
        CancellationToken cancellation)
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var prepared = await PrepareAsync(context, project, grantId, revision, grantSha256, pins, now, cancellation);
        // Check every already consumed preparation before selecting the next.
        foreach (var target in prepared.Targets)
        {
            var intent = prepared.History.SingleOrDefault(i => i.Operation == target.Payload.Operation);
            if (intent is not null)
            {
                var existing = await RequireReservationAsync(context, prepared, target, intent, cancellation);
                if (intent.State == CoordinationIntentState.Succeeded && existing.State == JobState.Succeeded)
                {
                    await RequireReceiptAsync(context, prepared, target, intent, existing, cancellation);
                    continue;
                }

                if ((intent.State == CoordinationIntentState.Reserved &&
                    existing.State is JobState.Queued or JobState.Admitted or JobState.Running) ||
                    (intent.State == CoordinationIntentState.Succeeded && existing.State == JobState.Running))
                {
                    return new CoordinationRepairReservation("Pending", existing.Id, false);
                }

                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            CoordinationHistory.RequireNoPending(prepared.Grant, prepared.History);
            await RequireIdleAsync(context, project, null, cancellation);
            if (await context.RepairProposals.AnyAsync(p => p.ProjectId == project &&
                p.ReviewId == target.Proposal.ReviewId, cancellation))
            {
                // An ordinary or differently-originated proposal cannot consume this grant's budget.
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var payload = target.Payload;
            var job = Job.Create(CoordinationRepairJob.JobKind, project, JsonSerializer.Serialize(payload, CoordinationJson),
                Sha256Hex.Parse(payload.Digest()), 1, now);
            var binding = new CoordinationIntentBinding(1, project.Value, grantId, revision, grantSha256,
                payload.Operation, prepared.QaResultSha256, payload.Digest(), job.Id.Value,
                CoordinationOperations.Role(payload.Operation), null, null, null);
            CoordinationHistory.RequireAvailable(prepared.Grant, prepared.History, binding, now);
            var reservation = CoordinationIntent.Reserve(prepared.Grant, binding, now);
            context.Jobs.Add(job);
            context.CoordinationIntents.Add(reservation);
            context.ActivityEvents.Add(ActivityEvent.Create(project, "JobQueued", now,
                new ActivityDetails(ReferenceType: "Job", ReferenceId: job.Id.Value,
                    PayloadJson: JsonSerializer.Serialize(new { kind = job.Kind, attempt = job.Attempt }))));
            context.ActivityEvents.Add(ActivityEvent.Create(project, "CoordinationRepairProposalReserved", now,
                new ActivityDetails(ReferenceType: "CoordinationIntent", ReferenceId: reservation.Id,
                    SourceSha256: prepared.SourceSha256, PayloadJson: ReservationPayload(binding))));
            await context.SaveChangesAsync(cancellation);
            return new CoordinationRepairReservation("Reserved", job.Id, true);
        }

        // Preparation is over. There is deliberately no repair or test dispatch.
        CoordinationHistory.RequireNoPending(prepared.Grant, prepared.History);
        await RequireIdleAsync(context, project, null, cancellation);
        prepared.Grant.Complete(now);
        var disposition = prepared.Targets.Count == 0 ? "StaticReviewCompleteRequiresTesting" : "NeedsOwnerRepairAuthority";
        context.ActivityEvents.Add(ActivityEvent.Create(project, "CoordinationSourcePreparationCompleted", now,
            new ActivityDetails(ReferenceType: "CoordinationGrant", ReferenceId: grantId,
                ReferenceSequence: revision, SourceSha256: prepared.SourceSha256,
                PayloadJson: JsonSerializer.Serialize(new
                {
                    schemaVersion = 1,
                    grantSha256,
                    disposition,
                    prepared.QaResultSha256,
                    proposalCount = prepared.Targets.Count,
                    receipts = prepared.History.Where(i => IsProposal(i.Operation))
                        .OrderBy(i => i.Operation).Select(i => i.ResultSha256).ToArray(),
                }))));
        await context.SaveChangesAsync(cancellation);
        return new CoordinationRepairReservation(disposition);
    }

    public async Task RequireAsync(JobContext job, bool queued, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation)
    {
        await TransactionAsync(async context =>
        {
            _ = await RequireCurrentAsync(context, job, queued, false, pins, now, cancellation);
            return true;
        }, cancellation);
    }

    public Task<string> CommitAsync(JobContext job, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation) => TransactionAsync(async context =>
    {
        var (prepared, target, intent, durable) = await RequireCurrentAsync(context, job, false, false, pins, now, cancellation);
        var proposal = target.Proposal;
        if (await context.RepairProposals.AnyAsync(p => p.ProjectId == prepared.Grant.ProjectId &&
            p.ReviewId == proposal.ReviewId, cancellation))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        // Use the original immutable proposal aggregate, with no triage decisions,
        // candidate paths, owner approval, repair session or source-write permission.
        context.RepairProposals.Add(proposal);
        var receipt = BuildReceipt(prepared, target, intent, durable, proposal);
        var result = CanonicalJson.Hash(receipt).Value;
        intent.Succeed(prepared.Grant, job.Id.Value, job.Attempt, result, now);
        context.ActivityEvents.Add(ActivityEvent.Create(prepared.Grant.ProjectId, "CoordinationRepairProposalPrepared", now,
            new ActivityDetails(ReferenceType: "CoordinationIntent", ReferenceId: intent.Id,
                SourceSha256: prepared.SourceSha256, PayloadJson: JsonSerializer.Serialize(receipt))));
        await context.SaveChangesAsync(cancellation);
        return result;
    }, cancellation);

    public async Task RequireCommittedAsync(JobContext job, string resultSha256, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation)
    {
        await TransactionAsync(async context =>
        {
            await RequireTerminalReceiptAsync(context, job, pins, resultSha256, now, cancellation);
            return true;
        }, cancellation);
    }

    internal static async Task RequireTerminalReceiptAsync(AppDbContext context, JobContext job,
        IReadOnlyList<CoordinationModel> pins, string resultSha256, DateTimeOffset now, CancellationToken cancellation)
    {
        var (prepared, target, intent, durable) = await RequireCurrentAsync(context, job, false, true, pins, now, cancellation);
        if (resultSha256 != intent.ResultSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        await RequireReceiptAsync(context, prepared, target, intent, durable, cancellation);
    }

    private static async Task<(Preparation Prepared, ProposalTarget Target, CoordinationIntent Intent, Job Job)>
        RequireCurrentAsync(AppDbContext context, JobContext supplied, bool queued, bool completed,
            IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation)
    {
        if (context.Database.CurrentTransaction is null || supplied.Kind != CoordinationRepairJob.JobKind || (queued && completed))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var project = supplied.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var input = supplied.Payload<CoordinationRepairJob>();
        var prepared = await PrepareAsync(context, project, input.GrantId, input.GrantRevision,
            input.GrantSha256, pins, now, cancellation);
        var target = prepared.Targets.SingleOrDefault(t => t.Payload.Operation == input.Operation)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var intent = prepared.History.SingleOrDefault(i => i.Operation == input.Operation)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var job = await RequireReservationAsync(context, prepared, target, intent, cancellation);
        if (target.Payload != input || job.Id != supplied.Id || job.PayloadJson != supplied.PayloadJson ||
            job.BindingSha256 != supplied.BindingSha256 || job.Attempt != supplied.Attempt ||
            job.Attempt != (queued ? 0 : 1) ||
            (completed ? job.State is not (JobState.Running or JobState.Succeeded) :
                job.State != (queued ? JobState.Queued : JobState.Running)) ||
            intent.State != (completed ? CoordinationIntentState.Succeeded : CoordinationIntentState.Reserved))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        // Later proposals may never leapfrog a qualifying earlier review.
        foreach (var prior in prepared.Targets.TakeWhile(t => t.Payload.Operation != input.Operation))
        {
            var predecessor = prepared.History.SingleOrDefault(i => i.Operation == prior.Payload.Operation)
                ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
            var priorJob = await RequireReservationAsync(context, prepared, prior, predecessor, cancellation);
            if (priorJob.State != JobState.Succeeded)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            await RequireReceiptAsync(context, prepared, prior, predecessor, priorJob, cancellation);
        }

        if (!queued && !completed)
        {
            _ = intent.RequireReserved(prepared.Grant, job.Id.Value, job.Attempt, now);
        }

        await RequireIdleAsync(context, project, job.Id, cancellation);
        return (prepared, target, intent, job);
    }

    private static async Task<Preparation> PrepareAsync(AppDbContext context, ProjectId project, string grantId,
        int revision, string grantSha256, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now,
        CancellationToken cancellation)
    {
        var grant = await context.CoordinationGrants.SingleOrDefaultAsync(g => g.ProjectId == project &&
            g.Id == grantId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var approved = grant.RequireApproved(revision, grantSha256, now);
        if (approved.Phase != CoordinationPhase.SourceAndReview || !approved.Models.SequenceEqual(pins))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var history = await context.CoordinationIntents.Where(i => i.ProjectId == project && i.GrantId == grantId)
            .ToListAsync(cancellation);
        foreach (var item in history)
        {
            _ = item.Binding(grant);
        }

        var lead = await ReadReviewAsync(AgentRole.LeadSoftwareEngineer, CoordinationOperation.LeadReview);
        var qa = await ReadReviewAsync(AgentRole.QaEngineer, CoordinationOperation.QaReview);
        var leadOrigin = lead.Binding.CoordinationOrigin!;
        var qaOrigin = qa.Binding.CoordinationOrigin!;
        if (qaOrigin.LeadJobId != lead.Job.Id.Value || qaOrigin.LeadIntentId != lead.Intent.Id ||
            qaOrigin.LeadResultSha256 != lead.Intent.ResultSha256 ||
            qaOrigin.SourceResultSha256 != leadOrigin.SourceResultSha256 ||
            qa.Binding.RunId != lead.Binding.RunId || qa.Binding.SourceSha256 != lead.Binding.SourceSha256 ||
            qa.Binding.LineageSha256 != lead.Binding.LineageSha256 || qa.Binding.PlanSha256 != lead.Binding.PlanSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var source = await EfEngineeringVerificationReader.ReadAsync(context, project, qa.Binding.RunId, cancellation);
        var targets = new List<ProposalTarget>();
        foreach (var review in new[] { lead, qa })
        {
            var role = SourceReviewRoles.FromJobKind(review.Job.Kind);
            var occurrences = await RequireCurrentReviewAsync(context, review.Review, role, source, cancellation, allowEmpty: true);
            if (!occurrences.Any(o => o.Finding.Severity is "Critical" or "Major"))
            {
                continue;
            }

            // Both review contracts require verbatim evidence for blockers. Do not
            // silently interpret an unsupported blocking claim as a clean result.
            if (occurrences.Any(o => (o.Finding.Severity is "Critical" or "Major") &&
                (string.IsNullOrWhiteSpace(o.Finding.SourceExcerpt) ||
                 !source.State.Sources.Any(f => f.Path == o.Finding.Path && f.Sha256 == o.Finding.FileSha256 &&
                    f.Content.Contains(o.Finding.SourceExcerpt!, StringComparison.Ordinal)))))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var proposal = RepairProposal.Create(project, review.Review, role, source.State, occurrences, now);
            var operation = role == AgentRole.LeadSoftwareEngineer ? CoordinationOperation.PrepareLeadRepairProposal
                : CoordinationOperation.PrepareQaRepairProposal;
            var payload = new CoordinationRepairJob(grantId, revision, grantSha256, operation,
                leadOrigin.SourceResultSha256, lead.Job.Id.Value, lead.Intent.ResultSha256!,
                qa.Job.Id.Value, qa.Intent.ResultSha256!, review.Binding.Digest(role), proposal.SnapshotSha256);
            targets.Add(new(role, payload, proposal));
        }

        if (history.Any(i => IsProposal(i.Operation) && !targets.Any(t => t.Payload.Operation == i.Operation)))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return new(grant, history, qa.Binding.SourceSha256, qa.Intent.ResultSha256!, targets);

        async Task<(CoordinationIntent Intent, Job Job, LeadReviewBinding Binding, LeadReviewRun Review)>
            ReadReviewAsync(AgentRole role, CoordinationOperation operation)
        {
            var intent = history.SingleOrDefault(i => i.Operation == operation)
                ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
            var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(intent.JobId) &&
                j.ProjectId == project, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
            if (intent.State != CoordinationIntentState.Succeeded || job.State != JobState.Succeeded ||
                job.Attempt != 1 || job.Kind != SourceReviewRoles.JobKind(role) || !Sha256Hex.IsValid(intent.ResultSha256))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var request = new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256);
            await EfLeadReviewStore.RequireLeadTerminalReceiptAsync(context, request, pins, intent.ResultSha256!, now, cancellation);
            var binding = DelegatedReviewEvidence.ReadReviewBinding(job, role);
            var review = await EfLeadReviewStore.FindAsync(context, project, job.Id, role, cancellation);
            return (intent, job, binding, review);
        }
    }

    private static bool IsProposal(CoordinationOperation operation) =>
        operation is CoordinationOperation.PrepareLeadRepairProposal or CoordinationOperation.PrepareQaRepairProposal;

    private static string ReservationPayload(CoordinationIntentBinding binding) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        intentSha256 = binding.Digest(),
        binding.JobId,
        binding.GrantSha256,
        binding.PredecessorSha256,
        binding.InputSha256,
    });

    private static async Task<Job> RequireReservationAsync(AppDbContext context, Preparation prepared,
        ProposalTarget target, CoordinationIntent intent, CancellationToken cancellation)
    {
        var binding = intent.Binding(prepared.Grant);
        var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(intent.JobId) &&
            j.ProjectId == prepared.Grant.ProjectId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var rows = await context.ActivityEvents.Where(e => e.ProjectId == prepared.Grant.ProjectId &&
            e.Kind == "CoordinationRepairProposalReserved" && e.ReferenceType == "CoordinationIntent" &&
            e.ReferenceId == intent.Id).Take(2).ToListAsync(cancellation);
        if (binding.Operation != target.Payload.Operation || binding.PredecessorSha256 != prepared.QaResultSha256 ||
            binding.InputSha256 != target.Payload.Digest() || job.Kind != CoordinationRepairJob.JobKind ||
            job.BindingSha256 != binding.InputSha256 || job.MaxAttempts != 1 || job.CreatedUtc != intent.CreatedUtc ||
            new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256)
                .Payload<CoordinationRepairJob>() != target.Payload ||
            rows.Count != 1 || rows[0].Actor != ActivityActor.Host || rows[0].Origin != ActivityOrigin.HostObservation ||
            rows[0].CreatedUtc != intent.CreatedUtc || rows[0].SourceSha256 != prepared.SourceSha256 ||
            rows[0].Model is not null || rows[0].PayloadJson != ReservationPayload(binding))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return job;
    }

    private static ProposalReceipt BuildReceipt(Preparation prepared, ProposalTarget target, CoordinationIntent intent,
        Job job, RepairProposal proposal) =>
        new(1, prepared.Grant.BindingSha256, intent.BindingSha256, job.Id.Value, target.Payload.Digest(),
            proposal.Id, proposal.SnapshotSha256, proposal.ReviewId.Value);

    private static async Task RequireReceiptAsync(AppDbContext context, Preparation prepared, ProposalTarget target,
        CoordinationIntent intent, Job job, CancellationToken cancellation)
    {
        var proposal = await context.RepairProposals.SingleOrDefaultAsync(p => p.ProjectId == prepared.Grant.ProjectId &&
            p.ReviewId == target.Proposal.ReviewId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        _ = proposal.Snapshot();
        var receipt = BuildReceipt(prepared, target, intent, job, proposal);
        var rows = await context.ActivityEvents.Where(e => e.ProjectId == prepared.Grant.ProjectId &&
            e.Kind == "CoordinationRepairProposalPrepared" && e.ReferenceType == "CoordinationIntent" &&
            e.ReferenceId == intent.Id).Take(2).ToListAsync(cancellation);
        if (intent.State != CoordinationIntentState.Succeeded || job.Attempt != 1 ||
            proposal.SnapshotSha256 != target.Payload.ProposalSha256 || proposal.CreatedUtc != intent.FinishedUtc ||
            proposal.Revision != 0 || proposal.Decisions().Count != 0 || proposal.CandidatePaths().Count != 0 ||
            intent.ResultSha256 != CanonicalJson.Hash(receipt).Value || rows.Count != 1 ||
            rows[0].Actor != ActivityActor.Host || rows[0].Origin != ActivityOrigin.HostObservation ||
            rows[0].CreatedUtc != intent.FinishedUtc || rows[0].SourceSha256 != prepared.SourceSha256 ||
            rows[0].Model is not null || rows[0].PayloadJson != JsonSerializer.Serialize(receipt))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    private static async Task RequireIdleAsync(AppDbContext context, ProjectId project, JobId? own,
        CancellationToken cancellation)
    {
        if (await context.Jobs.AnyAsync(j => j.ProjectId == project && (own == null || j.Id != own) &&
            (j.State == JobState.Queued || j.State == JobState.Admitted || j.State == JobState.Running), cancellation) ||
            await context.InferenceLeases.AnyAsync(l => l.ProjectId == project && l.State == InferenceLeaseState.Active, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }
    }
}
