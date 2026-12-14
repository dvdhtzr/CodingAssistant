using System.Text.Json;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfEngineeringStore : ICoordinationSourceAdmissionStore
{
    async Task<CoordinationSourceConfirmation> ICoordinationSourceAdmissionStore.PreviewSourceAsync(ProjectId project,
        string grantId, int revision, string grantSha256, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now,
        CancellationToken cancellation)
    {
        var preview = await PreviewCoordinatedSourceAsync(project, grantId, revision, grantSha256, pins, now, cancellation);
        return new(preview.Binding, preview.AdmissionSha256, preview.Confirmation);
    }

    async Task<CoordinationSourceAdmission> ICoordinationSourceAdmissionStore.ConfirmSourceAsync(ProjectId project,
        CoordinationSourceDecision decision, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now,
        CancellationToken cancellation)
    {
        var reservation = await ReserveCoordinatedSourceAsync(project, decision.GrantId, decision.Revision,
            decision.GrantSha256, decision.PlanRevision, decision.PlanSha256, decision.Confirmation, pins, now, cancellation);
        return new(reservation.State.Run.Id, reservation.JobId, reservation.Created);
    }

    internal sealed record CoordinatedSourcePreview(string AdmissionSha256, string Confirmation,
        CoordinationGrantBinding Binding);

    internal sealed record CoordinatedSourceReservation(EngineeringRunState State, JobId JobId, bool Created);

    // Internal only. A future Host adapter must resolve all three installed role model
    // identities, never accept them from a browser, and repeat the check at every
    // inference and commit boundary.
    internal async Task<CoordinatedSourcePreview> PreviewCoordinatedSourceAsync(ProjectId projectId,
        string grantId, int revision, string grantSha256, IReadOnlyList<CoordinationModel> currentModels,
        DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await KnowledgeContexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var prepared = await PrepareCoordinatedSourceAsync(context, projectId, grantId, revision,
            grantSha256, currentModels, now, cancellation);
        await transaction.CommitAsync(cancellation);
        return new(prepared.Admission, "ADMIT COORDINATED SOURCE " + prepared.Admission, prepared.Binding);
    }

    // No service or endpoint calls this until provider, commit, terminal outcome and
    // cancellation fences are integrated. Reservation repeats the preview checks in
    // its own transaction; a preview is not authority.
    internal async Task<CoordinatedSourceReservation> ReserveCoordinatedSourceAsync(ProjectId projectId,
        string grantId, int revision, string grantSha256, int planRevision, string planSha256,
        string confirmation, IReadOnlyList<CoordinationModel> currentModels, DateTimeOffset now,
        CancellationToken cancellation)
    {
        await using var context = await KnowledgeContexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        // A lost acknowledgement may be read back even after revocation or expiry.
        // It does not restore authority, and only a freshly committed reservation
        // may be scheduled by a future caller.
        var retained = await ReadSourceReservationAsync(context, projectId, grantId, revision,
            grantSha256, planRevision, planSha256, confirmation, cancellation);
        if (retained is not null)
        {
            await transaction.CommitAsync(cancellation);
            return retained;
        }

        var prepared = await PrepareCoordinatedSourceAsync(context, projectId, grantId, revision,
            grantSha256, currentModels, now, cancellation);
        var (grant, binding, planning, admission) = prepared;
        var plan = planning.RequireCurrentApprovedPlan();
        if (plan.Revision != planRevision || plan.PlanSha256 != planSha256 ||
            confirmation != "ADMIT COORDINATED SOURCE " + admission)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var pin = binding.Models.Single(m => m.Role == AgentRole.SoftwareEngineer);
        var model = pin.Name;
        var modelDigest = pin.Digest;
        var history = await context.CoordinationIntents.Where(i =>
            i.ProjectId == projectId && i.GrantId == grantId).ToListAsync(cancellation);
        var state = EngineeringRunState.Admit(planning, model, now);
        // Deliberately distinct from the ordinary plan-only job binding. Until
        // the coordinated handler is wired, ordinary admission rejects this job.
        var payload = new EngineeringRunJob(projectId.Value, state.Run.Id, CoordinationAdmissionSha256: admission);
        var job = Job.Create(EngineeringService.JobKind, projectId,
            JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            Sha256Hex.Parse(admission), 1, now);
        var intentBinding = new CoordinationIntentBinding(1, projectId.Value, grantId,
            revision, grantSha256, CoordinationOperation.AdmitInitialSource,
            grantSha256, admission, job.Id.Value, AgentRole.SoftwareEngineer,
            model, modelDigest, admission);
        CoordinationHistory.RequireAvailable(grant, history, intentBinding, now);
        var intent = CoordinationIntent.Reserve(grant, intentBinding, now);
        state.AttachJob(job.Id);
        context.Jobs.Add(job);
        context.CoordinationIntents.Add(intent);
        context.ActivityEvents.Add(ActivityEvent.Create(projectId, "CoordinationSourceConfirmed", now,
            new ActivityDetails(Actor: ActivityActor.HumanOwner, ReferenceType: "CoordinationIntent", ReferenceId: intent.Id,
                PayloadJson: SourceConfirmationJson(admission, state.Run.Id, job.Id.Value, grantSha256))));
        context.ActivityEvents.Add(ActivityEvent.Create(projectId, "JobQueued", now,
            new ActivityDetails(ReferenceType: "Job", ReferenceId: job.Id.Value,
                PayloadJson: JsonSerializer.Serialize(new { kind = job.Kind, attempt = job.Attempt }))));
        await SaveAsync(context, state, null, ErrorCode.BuildBusy, cancellation);
        await transaction.CommitAsync(cancellation);
        return new(state, job.Id, true);
    }

    internal static async Task<(CoordinationGrant Grant, CoordinationGrantBinding Binding,
        PlanningState Planning, string Admission)> PrepareCoordinatedSourceAsync(AppDbContext context,
        ProjectId projectId, string grantId, int revision, string grantSha256,
        IReadOnlyList<CoordinationModel> currentModels, DateTimeOffset now, CancellationToken cancellation)
    {
        var grant = await context.CoordinationGrants.SingleOrDefaultAsync(g =>
            g.ProjectId == projectId && g.Id == grantId, cancellation)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var binding = grant.RequireApproved(revision, grantSha256, now);
        if (binding.Phase != CoordinationPhase.SourceAndReview || !binding.Models.SequenceEqual(currentModels))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var project = await EfProjectStore.FindAsync(context, projectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var planning = await EfPlanningStore.LoadAsync(context, projectId, cancellation);
        var interview = await EfInterviewStore.LoadAsync(context, projectId, cancellation);
        _ = planning.RequireCurrentApprovedPlan();
        RequireOrdinaryKnowledgePlan(planning);
        var latest = await context.EngineeringRuns.Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id)
            .FirstOrDefaultAsync(cancellation);
        var baseline = CoordinationPlanning.CaptureBaseline(project, interview, planning, latest?.Id);
        if (baseline != binding.Baseline)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (latest?.Status == EngineeringRunStatus.Running ||
            await context.CoordinationIntents.AnyAsync(i => i.ProjectId == projectId && i.GrantId == grantId, cancellation) ||
            await context.Jobs.AnyAsync(j => j.ProjectId == projectId &&
                (j.State == JobState.Queued || j.State == JobState.Admitted || j.State == JobState.Running), cancellation) ||
            await context.InferenceLeases.AnyAsync(l => l.ProjectId == projectId && l.State == InferenceLeaseState.Active, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }

        return (grant, binding, planning, SourceAdmissionDigest(binding));
    }

    private static async Task<CoordinatedSourceReservation?> ReadSourceReservationAsync(AppDbContext context,
        ProjectId projectId, string grantId, int revision, string grantSha256, int planRevision, string planSha256,
        string confirmation, CancellationToken cancellation)
    {
        var intent = await context.CoordinationIntents.SingleOrDefaultAsync(i => i.ProjectId == projectId &&
            i.GrantId == grantId && i.Operation == CoordinationOperation.AdmitInitialSource, cancellation);
        if (intent is null)
        {
            return null;
        }

        var grant = await context.CoordinationGrants.SingleOrDefaultAsync(g => g.ProjectId == projectId &&
            g.Id == grantId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var binding = grant.Binding();
        var admission = SourceAdmissionDigest(binding);
        var intentBinding = intent.Binding(grant);
        if (binding.Phase != CoordinationPhase.SourceAndReview || grant.Revision != revision ||
            grant.BindingSha256 != grantSha256 || binding.Baseline.Plan != new CoordinationArtifact(planRevision, planSha256) ||
            confirmation != "ADMIT COORDINATED SOURCE " + admission ||
            intentBinding.SourceAdmissionSha256 != admission || intentBinding.InputSha256 != admission ||
            intentBinding.PredecessorSha256 != grantSha256)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(intent.JobId) &&
            j.ProjectId == projectId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var payload = JsonSerializer.Deserialize<EngineeringRunJob>(job.PayloadJson, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (job.Kind != EngineeringService.JobKind || job.BindingSha256 != admission ||
            job.MaxAttempts != 1 || payload is null || payload.ProjectId != projectId.Value ||
            payload.CoordinationAdmissionSha256 != admission || payload.KnowledgeGrant is not null ||
            payload.KnowledgePreviousRunId is not null || payload.BoundedAdmissionSha256 is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var state = await LoadAsync(context, projectId, HexId.Require(payload.RunId), cancellation);
        if (state.Run.JobId != job.Id || state.Run.Model != intentBinding.Model ||
            state.Run.PlanRevision != planRevision || state.Run.PlanSha256 != planSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        await RequireSourceConfirmationAsync(context, grant, intent, state.Run.Id, job.Id, admission, cancellation);
        return new(state, job.Id, false);
    }

    private static string SourceAdmissionDigest(CoordinationGrantBinding binding)
    {
        var plan = binding.Baseline.Plan ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var pin = binding.Models.Single(m => m.Role == AgentRole.SoftwareEngineer);
        return CanonicalJson.Hash(new
        {
            schemaVersion = 1,
            projectId = binding.ProjectId,
            grantId = binding.GrantId,
            revision = binding.Revision,
            grantSha256 = binding.Digest(),
            planRevision = plan.Revision,
            planSha256 = plan.Sha256,
            baseline = binding.Baseline,
            model = pin.Name,
            modelDigest = pin.Digest,
        }).Value;
    }

    private static string SourceConfirmationJson(string admission, string runId, string jobId, string grantSha256) =>
        JsonSerializer.Serialize(new { admission, runId, jobId, grantSha256 });

    // The shared transaction-local authority reader for future guarded provider and
    // source-write adapters. This verifies persisted authority, not a model response.
    // It deliberately does not enable the engineering handler by itself.
    internal static async Task<(EngineeringRunState State, CoordinationGrant Grant, CoordinationIntent Intent)>
        RequireCoordinatedSourceAsync(AppDbContext context, JobContext supplied, bool queued,
            IReadOnlyList<CoordinationModel> currentModels, DateTimeOffset now, CancellationToken cancellation,
            bool completed = false)
    {
        if (context.Database.CurrentTransaction is null || (queued && completed))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var projectId = supplied.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var payload = supplied.Payload<EngineeringRunJob>();
        var admission = payload.CoordinationAdmissionSha256;
        var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == supplied.Id && j.ProjectId == projectId, cancellation)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        if (!Sha256Hex.IsValid(admission) || payload.ProjectId != projectId.Value ||
            payload.BoundedAdmissionSha256 is not null || payload.KnowledgeGrant is not null ||
            payload.KnowledgePreviousRunId is not null || job.Kind != EngineeringService.JobKind ||
            supplied.Kind != job.Kind || job.PayloadJson != supplied.PayloadJson ||
            job.Attempt != supplied.Attempt || job.BindingSha256 != supplied.BindingSha256 ||
            job.BindingSha256 != admission || job.MaxAttempts != 1 ||
            (completed ? job.State is not (JobState.Running or JobState.Succeeded) :
                job.State != (queued ? JobState.Queued : JobState.Running)) || job.Attempt != (queued ? 0 : 1))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var intent = await context.CoordinationIntents.SingleOrDefaultAsync(i => i.ProjectId == projectId &&
            i.JobId == job.Id.Value, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var grant = await context.CoordinationGrants.SingleOrDefaultAsync(g => g.ProjectId == projectId &&
            g.Id == intent.GrantId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var binding = grant.RequireApproved(grant.Revision, grant.BindingSha256, now);
        var intentBinding = intent.Binding(grant);
        if (binding.Phase != CoordinationPhase.SourceAndReview || !binding.Models.SequenceEqual(currentModels) ||
            intent.Operation != CoordinationOperation.AdmitInitialSource ||
            intent.State != (completed ? CoordinationIntentState.Succeeded : CoordinationIntentState.Reserved) ||
            intentBinding.SourceAdmissionSha256 != admission || intentBinding.InputSha256 != admission ||
            intentBinding.PredecessorSha256 != grant.BindingSha256 || SourceAdmissionDigest(binding) != admission)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (!queued && !completed)
        {
            _ = intent.RequireReserved(grant, job.Id.Value, job.Attempt, now);
        }

        var state = await LoadAsync(context, projectId, HexId.Require(payload.RunId), cancellation);
        state.RequireBinding();
        RequireOrdinaryKnowledgePlan(state.Planning);
        var project = await EfProjectStore.FindAsync(context, projectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var interview = await EfInterviewStore.LoadAsync(context, projectId, cancellation);
        var latest = await context.EngineeringRuns.Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id)
            .FirstOrDefaultAsync(cancellation);
        var previous = await context.EngineeringRuns.Where(r => r.ProjectId == projectId && r.Id != state.Run.Id)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id)
            .FirstOrDefaultAsync(cancellation);
        if (state.Run.JobId != job.Id ||
            state.Run.Status != (completed ? EngineeringRunStatus.Generated : EngineeringRunStatus.Running) ||
            state.Run.Model != intentBinding.Model || latest != state.Run.Id ||
            CoordinationPlanning.CaptureBaseline(project, interview, state.Planning, previous) != binding.Baseline)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        await RequireSourceConfirmationAsync(context, grant, intent, state.Run.Id, job.Id, admission!, cancellation);
        return (state, grant, intent);
    }

    internal static async Task RequireSourceConfirmationAsync(AppDbContext context, CoordinationGrant grant,
        CoordinationIntent intent, string runId, JobId jobId, string admission, CancellationToken cancellation)
    {
        var receipts = await context.ActivityEvents.Where(e => e.ProjectId == grant.ProjectId &&
            e.Kind == "CoordinationSourceConfirmed" && e.ReferenceType == "CoordinationIntent" &&
            e.ReferenceId == intent.Id).Take(2).ToListAsync(cancellation);
        if (receipts.Count != 1 || receipts[0].Actor != ActivityActor.HumanOwner ||
            receipts[0].Origin != ActivityOrigin.HostObservation || receipts[0].CreatedUtc != intent.CreatedUtc ||
            receipts[0].PayloadJson != SourceConfirmationJson(admission, runId, jobId.Value, grant.BindingSha256))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }
}
