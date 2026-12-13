using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfEngineeringStore
{
    // Transactional foundation only. No service or endpoint calls this method until
    // provider, commit, terminal outcome and cancellation fences are integrated.
    internal async Task<EngineeringRunState> ReserveCoordinatedSourceAsync(ProjectId projectId,
        string grantId, int revision, string grantSha256, int planRevision, string planSha256,
        string confirmation, string model, string modelDigest, DateTimeOffset now,
        CancellationToken cancellation)
    {
        await using var context = await KnowledgeContexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var grant = await context.CoordinationGrants.SingleOrDefaultAsync(g =>
            g.ProjectId == projectId && g.Id == grantId, cancellation)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var binding = grant.RequireApproved(revision, grantSha256, now);
        if (binding.Phase != CoordinationPhase.SourceAndReview)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var project = await EfProjectStore.FindAsync(context, projectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var planning = await EfPlanningStore.LoadAsync(context, projectId, cancellation);
        var interview = await EfInterviewStore.LoadAsync(context, projectId, cancellation);
        var plan = planning.RequireCurrentApprovedPlan();
        RequireOrdinaryKnowledgePlan(planning);
        var latest = await context.EngineeringRuns.Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id)
            .FirstOrDefaultAsync(cancellation);
        var baseline = CoordinationPlanning.CaptureBaseline(project, interview, planning, latest?.Id);
        var pin = binding.Models.Single(m => m.Role == AgentRole.SoftwareEngineer);
        if (baseline != binding.Baseline || plan.Revision != planRevision ||
            plan.PlanSha256 != planSha256 || pin.Name != model || pin.Digest != modelDigest ||
            latest?.Status == EngineeringRunStatus.Running)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var admission = CanonicalJson.Hash(new
        {
            schemaVersion = 1,
            projectId = projectId.Value,
            grantId,
            revision,
            grantSha256,
            planRevision,
            planSha256,
            baseline,
            model,
            modelDigest,
        }).Value;
        if (confirmation != "ADMIT COORDINATED SOURCE " + admission)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var history = await context.CoordinationIntents.Where(i =>
            i.ProjectId == projectId && i.GrantId == grantId).ToListAsync(cancellation);
        if (history.Count != 0 || await context.Jobs.AnyAsync(j => j.ProjectId == projectId &&
            (j.State == JobState.Queued || j.State == JobState.Admitted || j.State == JobState.Running), cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }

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
            new ActivityDetails(ReferenceType: "CoordinationIntent", ReferenceId: intent.Id,
                PayloadJson: JsonSerializer.Serialize(new
                {
                    admission,
                    runId = state.Run.Id,
                    jobId = job.Id.Value,
                    grantSha256,
                }))));
        context.ActivityEvents.Add(ActivityEvent.Create(projectId, "JobQueued", now,
            new ActivityDetails(ReferenceType: "Job", ReferenceId: job.Id.Value,
                PayloadJson: JsonSerializer.Serialize(new { kind = job.Kind, attempt = job.Attempt }))));
        await SaveAsync(context, state, null, ErrorCode.BuildBusy, cancellation);
        await transaction.CommitAsync(cancellation);
        return state;
    }
}
