using CodingAssistant.Application.Coordination;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Persisted planning lifecycle. Reservation commits before a caller may signal
/// the existing JobRunner. Repeated wake-ups never authorize scheduling a retained job.</summary>
internal sealed partial class EfCoordinationPlanningLifecycleStore(IDbContextFactory<AppDbContext> contexts,
    TimeProvider clock) : ICoordinationPlanningLifecycleStore, ICoordinationSourceLifecycleStore, ICoordinationJobCancellationFence
{
    private IDbContextFactory<AppDbContext> Contexts => contexts;
    private TimeProvider Clock => clock;

    public Task<CoordinationPlanningGrantView> PreviewAsync(ProjectId project,
        IReadOnlyList<CoordinationModel> models, DateTimeOffset expiresUtc, CancellationToken cancellation) =>
        PreviewCoreAsync(project, CoordinationPhase.Planning, models, expiresUtc, cancellation);

    private async Task<CoordinationPlanningGrantView> PreviewCoreAsync(ProjectId project, CoordinationPhase phase,
        IReadOnlyList<CoordinationModel> models, DateTimeOffset expiresUtc, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var now = clock.GetUtcNow();
        if (await context.CoordinationGrants.AnyAsync(g => g.ProjectId == project &&
            (g.State == CoordinationGrantState.Proposed || g.State == CoordinationGrantState.Approved), cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }

        await RequireIdleAsync(context, project, cancellation);
        var revision = (await context.CoordinationGrants.Where(g => g.ProjectId == project &&
            g.Phase == phase).MaxAsync(g => (int?)g.Revision, cancellation) ?? 0) + 1;
        var baseline = await BaselineAsync(context, project, cancellation);
        if (phase == CoordinationPhase.SourceAndReview)
        {
            var planning = await EfPlanningStore.LoadAsync(context, project, cancellation);
            _ = planning.RequireCurrentApprovedPlan();
            EfEngineeringStore.RequireOrdinarySourcePlan(planning);
        }

        var grant = CoordinationGrant.Propose(new(1, project.Value, HexId.New(), revision,
            phase, baseline, [.. CoordinationOperations.For(phase)],
            [.. models], CoordinationGrantBinding.OrdinaryContext, now, expiresUtc));
        context.CoordinationGrants.Add(grant);
        context.ActivityEvents.Add(Event(grant, "CoordinationGrantProposed", now, ActivityActor.HumanOwner));
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return View(grant, []);
    }

    public Task<CoordinationPlanningGrantView> ApproveAsync(ProjectId project, CoordinationGrantDecision decision,
        IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation) =>
        ApproveCoreAsync(project, CoordinationPhase.Planning, decision, currentModels, cancellation);

    private async Task<CoordinationPlanningGrantView> ApproveCoreAsync(ProjectId project, CoordinationPhase phase,
        CoordinationGrantDecision decision, IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var grant = await ExactAsync(context, project, decision.GrantId, cancellation, phase);
        var now = clock.GetUtcNow();
        var binding = grant.Binding();
        if (phase == CoordinationPhase.SourceAndReview)
        {
            var planning = await EfPlanningStore.LoadAsync(context, project, cancellation);
            _ = planning.RequireCurrentApprovedPlan();
            EfEngineeringStore.RequireOrdinarySourcePlan(planning);
        }

        await RequireIdleAsync(context, project, cancellation);
        if (await context.CoordinationGrants.AnyAsync(g => g.ProjectId == project && g.Id != grant.Id &&
                (g.State == CoordinationGrantState.Proposed || g.State == CoordinationGrantState.Approved), cancellation) ||
            binding.Baseline != await BaselineAsync(context, project, cancellation) ||
            !binding.Models.SequenceEqual(currentModels))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        grant.Approve(decision.Revision, decision.BindingSha256, decision.Confirmation, now);
        context.ActivityEvents.Add(Event(grant, "CoordinationGrantApproved", now, ActivityActor.HumanOwner));
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return View(grant, []);
    }

    public Task<CoordinationPlanningGrantView?> ReadAsync(ProjectId project, CancellationToken cancellation) =>
        ReadCoreAsync(project, CoordinationPhase.Planning, cancellation);

    private async Task<CoordinationPlanningGrantView?> ReadCoreAsync(ProjectId project, CoordinationPhase phase,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var grant = await context.CoordinationGrants.Where(g => g.ProjectId == project &&
            g.Phase == phase).OrderByDescending(g => g.Revision).FirstOrDefaultAsync(cancellation);
        return grant is null ? null : View(grant, await HistoryAsync(context, grant, cancellation));
    }

    public Task<IReadOnlyList<JobId>> RevokeAsync(ProjectId project, CoordinationGrantDecision decision,
        CancellationToken cancellation) => RevokeCoreAsync(project, CoordinationPhase.Planning, decision, cancellation);

    private async Task<IReadOnlyList<JobId>> RevokeCoreAsync(ProjectId project, CoordinationPhase phase,
        CoordinationGrantDecision decision, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var grant = await ExactAsync(context, project, decision.GrantId, cancellation, phase);
        var now = clock.GetUtcNow();
        grant.Revoke(decision.Revision, decision.BindingSha256, decision.Confirmation, now);
        var history = await HistoryAsync(context, grant, cancellation);
        var jobs = new List<JobId>();
        foreach (var intent in history)
        {
            if (intent.State == CoordinationIntentState.Reserved)
            {
                intent.Stop(grant, CoordinationIntentState.Cancelled, CoordinationStopReason.OwnerStopped, now);
            }

            // A committed artifact may exist even while its runner is unwinding.
            // Fence authority first, then signal cancellation after commit.
            jobs.Add(JobId.Parse(intent.JobId));
        }

        await FenceLeasesAsync(context, grant, history, now, cancellation);
        context.ActivityEvents.Add(Event(grant, "CoordinationGrantRevoked", now, ActivityActor.HumanOwner));
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return jobs;
    }

    public async Task<CoordinationWakeResult> AdvanceAsync(ProjectId project, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var grant = await ActiveAsync(context, project, cancellation);
        if (grant is null || grant.State != CoordinationGrantState.Approved)
        {
            return new("NoApprovedGrant");
        }

        var now = clock.GetUtcNow();
        var history = await HistoryAsync(context, grant, cancellation);
        if (now >= grant.ExpiresUtc)
        {
            await StopAndFenceAsync(context, grant, history, CoordinationStopReason.Expired, now, cancellation);
            await CommitAsync();
            return new("Expired");
        }

        foreach (var intent in history)
        {
            _ = intent.Binding(grant);
            var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(intent.JobId), cancellation);
            if (job is null || job.ProjectId != project || job.Kind != CoordinationPlanningJob.JobKind)
            {
                return await InterruptAsync(CoordinationStopReason.UncertainOutcome);
            }

            if (job.State is JobState.Queued or JobState.Admitted or JobState.Running)
            {
                return new("Pending", job.Id);
            }

            if (job.State != JobState.Succeeded || intent.State != CoordinationIntentState.Succeeded)
            {
                return await InterruptAsync(intent.State == CoordinationIntentState.Succeeded ||
                    job.State == JobState.Succeeded ? CoordinationStopReason.UncertainOutcome :
                    CoordinationStopReason.FailedPredecessor);
            }

            await EfCoordinationPlanningFence.RequireReceiptAsync(context, grant, intent, cancellation);
        }

        var selected = await EfCoordinationPlanningFence.SelectAsync(context, grant, history, now, cancellation);
        if (selected.Disposition == CoordinationPlanningDisposition.Completed)
        {
            grant.Complete(now);
            context.ActivityEvents.Add(Event(grant, "CoordinationGrantCompleted", now));
            await CommitAsync();
            return new("Completed");
        }

        if (selected.Disposition == CoordinationPlanningDisposition.Blocked)
        {
            return await InterruptAsync(CoordinationStopReason.ScopeChanged);
        }

        if (selected.Disposition != CoordinationPlanningDisposition.Ready)
        {
            return new(selected.Reason);
        }

        if (await context.Jobs.AnyAsync(j => j.ProjectId == project &&
            (j.State == JobState.Queued || j.State == JobState.Admitted || j.State == JobState.Running), cancellation) ||
            await context.InferenceLeases.AnyAsync(l => l.ProjectId == project &&
                l.State == CodingAssistant.Domain.Inference.InferenceLeaseState.Active, cancellation))
        {
            return await InterruptAsync(CoordinationStopReason.ConflictingOperation);
        }

        var reservation = await EfCoordinationPlanningFence.ReserveAsync(context, project, grant.Id,
            grant.Revision, grant.BindingSha256, now, cancellation);
        if (reservation is null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        await CommitAsync();
        return new("Reserved", reservation.Id, reservation.Created);

        async Task CommitAsync()
        {
            await context.SaveChangesAsync(cancellation);
            await transaction.CommitAsync(cancellation);
        }

        async Task<CoordinationWakeResult> InterruptAsync(CoordinationStopReason reason)
        {
            await StopAndFenceAsync(context, grant, history, reason, now, cancellation);
            await CommitAsync();
            return new(reason.ToString());
        }
    }

    public Task<IReadOnlyList<JobId>> InterruptAsync(ProjectId project, string grantId, int revision,
        string bindingSha256, CoordinationStopReason reason, CancellationToken cancellation) =>
        InterruptCoreAsync(project, CoordinationPhase.Planning, grantId, revision, bindingSha256, reason, cancellation);

    private async Task<IReadOnlyList<JobId>> InterruptCoreAsync(ProjectId project, CoordinationPhase phase,
        string grantId, int revision, string bindingSha256, CoordinationStopReason reason, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var grant = await ExactAsync(context, project, grantId, cancellation, phase);
        _ = grant.Binding();
        if (grant.Revision != revision || grant.BindingSha256 != bindingSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (grant.State is not (CoordinationGrantState.Proposed or CoordinationGrantState.Approved))
        {
            return [];
        }

        var history = await HistoryAsync(context, grant, cancellation);
        var now = clock.GetUtcNow();
        await StopAndFenceAsync(context, grant, history, now >= grant.ExpiresUtc ? CoordinationStopReason.Expired : reason,
            now, cancellation);
        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return history.Select(i => JobId.Parse(i.JobId)).ToArray();
    }

    public async Task RecoverAsync(CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var active = await context.CoordinationGrants.Where(g => g.State == CoordinationGrantState.Proposed ||
            g.State == CoordinationGrantState.Approved).ToListAsync(cancellation);
        var now = clock.GetUtcNow();
        foreach (var grant in active)
        {
            var history = await HistoryAsync(context, grant, cancellation);
            var uncertain = false;
            foreach (var intent in history)
            {
                var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(intent.JobId), cancellation);
                uncertain |= intent.State == CoordinationIntentState.Reserved ||
                    job is not { State: JobState.Succeeded } && intent.State == CoordinationIntentState.Succeeded;
            }

            await StopAndFenceAsync(context, grant, history, now >= grant.ExpiresUtc ? CoordinationStopReason.Expired :
                uncertain ? CoordinationStopReason.UncertainOutcome : CoordinationStopReason.HostRestart, now, cancellation);
        }

        await context.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
    }

    internal static async Task StopAndFenceAsync(AppDbContext context, CoordinationGrant grant,
        IReadOnlyList<CoordinationIntent> history, CoordinationStopReason reason, DateTimeOffset now,
        CancellationToken cancellation)
    {
        Stop(context, grant, history, reason, now);
        await FenceLeasesAsync(context, grant, history, now, cancellation);
    }

    // Fence only provider requests attached to this grant's exact durable jobs.
    // Accepted historical leases are immutable. A stopped lease is not evidence
    // that a provider acknowledged cancellation; it can no longer admit a result.
    private static async Task FenceLeasesAsync(AppDbContext context, CoordinationGrant grant,
        IReadOnlyList<CoordinationIntent> history, DateTimeOffset now, CancellationToken cancellation)
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var leases = await context.InferenceLeases.Where(l => l.ProjectId == grant.ProjectId &&
            l.State == InferenceLeaseState.Active).ToListAsync(cancellation);
        foreach (var intent in history)
        {
            var binding = intent.Binding(grant);
            var jobId = JobId.Parse(intent.JobId);
            string? reference = null;
            string? prefix = null;
            switch (intent.Operation)
            {
                case CoordinationOperation.AdmitInitialSource:
                    var runId = await context.EngineeringRuns.Where(r => r.ProjectId == grant.ProjectId &&
                        r.JobId == jobId).Select(r => r.Id).SingleOrDefaultAsync(cancellation);
                    if (runId is not null)
                    {
                        prefix = "engineering:" + runId + ":";
                    }

                    break;
                case CoordinationOperation.LeadReview:
                    prefix = "lead-review:" + intent.JobId + ":";
                    break;
                case CoordinationOperation.QaReview:
                    prefix = "qa-review:" + intent.JobId + ":";
                    break;
                case CoordinationOperation.PrepareLeadRepairProposal:
                case CoordinationOperation.PrepareQaRepairProposal:
                    break; // deterministic preparation has no provider lease
                default:
                    reference = "coordination:" + intent.JobId;
                    break;
            }

            foreach (var lease in leases.Where(l => l.State == InferenceLeaseState.Active && l.Role == binding.Role &&
                l.Model == binding.Model && (reference == l.ReferenceId ||
                    (prefix is not null && l.ReferenceId.StartsWith(prefix, StringComparison.Ordinal)))))
            {
                lease.Finish(InferenceLeaseState.Interrupted, now);
                context.ActivityEvents.Add(ActivityEvent.Create(grant.ProjectId, "CoordinationProviderLeaseFenced", now,
                    new ActivityDetails(ActivityActors.From(lease.Role), ReferenceType: "OllamaRequest",
                        ReferenceId: lease.Id, SourceSha256: lease.SourceSha256, Model: lease.Model)));
            }
        }
    }

    internal static void Stop(AppDbContext context, CoordinationGrant grant, IReadOnlyList<CoordinationIntent> history,
        CoordinationStopReason reason, DateTimeOffset now)
    {
        foreach (var intent in history.Where(i => i.State == CoordinationIntentState.Reserved))
        {
            intent.Stop(grant, CoordinationIntentState.Interrupted, reason, now);
        }

        if (reason == CoordinationStopReason.Expired)
        {
            grant.Expire(now);
        }
        else
        {
            grant.Interrupt(reason, now);
        }

        context.ActivityEvents.Add(Event(grant, "CoordinationGrantInterrupted", now));
    }

    private static ActivityEvent Event(CoordinationGrant grant, string kind, DateTimeOffset now,
        ActivityActor actor = ActivityActor.Host) => ActivityEvent.Create(grant.ProjectId, kind, now,
        new ActivityDetails(Actor: actor, ReferenceType: "CoordinationGrant", ReferenceId: grant.Id,
            ReferenceSequence: grant.Revision));

    private static CoordinationPlanningGrantView View(CoordinationGrant grant, IReadOnlyList<CoordinationIntent> history) =>
        new(grant.Binding(), grant.BindingSha256, grant.State, grant.StopReason, history.OrderBy(i => i.Operation)
            .Select(i =>
            {
                _ = i.Binding(grant);
                return new CoordinationOperationView(i.Id, i.JobId, i.Operation, i.State, i.ResultSha256, i.StopReason);
            }).ToArray());

    private static Task<List<CoordinationIntent>> HistoryAsync(AppDbContext context, CoordinationGrant grant,
        CancellationToken cancellation) => context.CoordinationIntents.Where(i => i.ProjectId == grant.ProjectId &&
            i.GrantId == grant.Id).ToListAsync(cancellation);

    private static Task<CoordinationGrant?> ActiveAsync(AppDbContext context, ProjectId project, CancellationToken cancellation) =>
        context.CoordinationGrants.SingleOrDefaultAsync(g => g.ProjectId == project && g.Phase == CoordinationPhase.Planning &&
            (g.State == CoordinationGrantState.Proposed || g.State == CoordinationGrantState.Approved), cancellation);

    private static async Task<CoordinationGrant> ExactAsync(AppDbContext context, ProjectId project, string id,
        CancellationToken cancellation, CoordinationPhase phase = CoordinationPhase.Planning) => await context.CoordinationGrants.SingleOrDefaultAsync(g =>
        g.ProjectId == project && g.Phase == phase && g.Id == id, cancellation)
        ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);

    private static async Task<CoordinationBaseline> BaselineAsync(AppDbContext context, ProjectId id, CancellationToken cancellation)
    {
        var project = await context.Projects.SingleOrDefaultAsync(p => p.Id == id, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var interview = await EfInterviewStore.LoadAsync(context, id, cancellation);
        var planning = await EfPlanningStore.LoadAsync(context, id, cancellation);
        var run = await context.EngineeringRuns.Where(r => r.ProjectId == id).OrderByDescending(r => r.CreatedUtc)
            .ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellation);
        return CoordinationPlanning.CaptureBaseline(project, interview, planning, run);
    }

    private static async Task RequireIdleAsync(AppDbContext context, ProjectId project, CancellationToken cancellation)
    {
        if (await context.Jobs.AnyAsync(j => j.ProjectId == project &&
            (j.State == JobState.Queued || j.State == JobState.Admitted || j.State == JobState.Running), cancellation) ||
            await context.InferenceLeases.AnyAsync(l => l.ProjectId == project &&
                l.State == CodingAssistant.Domain.Inference.InferenceLeaseState.Active, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }
    }
}
