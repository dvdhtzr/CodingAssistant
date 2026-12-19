using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfEngineeringStore : IEngineeringKnowledgeStore
{
    public async Task<KnowledgeEngineeringWork> PreviewAsync(ProjectId projectId, int planRevision, string planSha256,
        CancellationToken cancellation)
    {
        await using var context = await KnowledgeContexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var work = await PrepareKnowledgeAsync(context, projectId, planRevision, planSha256, cancellation);
        await transaction.CommitAsync(cancellation);
        return work.Work;
    }

    public async Task<EngineeringRunState> AdmitAsync(ProjectId projectId, KnowledgeEngineeringWork work,
        KnowledgeJobGrant grant, string? confirmation, DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await KnowledgeContexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var current = await PrepareKnowledgeAsync(context, projectId, work.PlanRevision, work.PlanSha256, cancellation);
        if (current.Work != work)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        grant.RequireBinding(projectId, AgentRole.SoftwareEngineer, work.Digest(projectId), grant.Model,
            grant.ModelDigest, confirmation);
        var state = EngineeringRunState.Admit(current.Planning, grant.Model, now);
        var payload = new EngineeringRunJob(projectId.Value, state.Run.Id, KnowledgeGrant: grant,
            KnowledgePreviousRunId: work.PreviousRunId);
        var job = Job.Create(EngineeringService.JobKind, projectId,
            JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            Sha256Hex.Parse(grant.Digest()), 1, now);
        state.AttachJob(job.Id);
        await EfKnowledgeJobAdmission.AddAsync(context, job, state.Run.Id, grant, confirmation, now, cancellation);
        context.Jobs.Add(job);
        context.ActivityEvents.Add(ActivityEvent.Create(projectId, "JobQueued", now,
            new ActivityDetails(ReferenceType: "Job", ReferenceId: job.Id.Value,
                PayloadJson: JsonSerializer.Serialize(new { kind = job.Kind, attempt = job.Attempt }))));
        await SaveAsync(context, state, null, ErrorCode.BuildBusy, cancellation);
        await transaction.CommitAsync(cancellation);
        return state;
    }

    private static async Task<(KnowledgeEngineeringWork Work, CodingAssistant.Domain.Planning.PlanningState Planning)> PrepareKnowledgeAsync(
        AppDbContext context, ProjectId projectId, int planRevision, string planSha256, CancellationToken cancellation)
    {
        _ = await EfProjectStore.FindAsync(context, projectId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        await RequireNoApprovedSourceCoordinationAsync(context, projectId, cancellation);
        var planning = await EfPlanningStore.LoadAsync(context, projectId, cancellation);
        var plan = planning.RequireCurrentApprovedPlan();
        if (plan.Revision != planRevision || plan.PlanSha256 != planSha256)
        {
            throw new DomainException(ErrorCode.StaleImplementationPlan);
        }

        RequireOrdinaryKnowledgePlan(planning);

        var latest = await context.EngineeringRuns.Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellation);
        if (latest?.Status == EngineeringRunStatus.Running)
        {
            throw new DomainException(ErrorCode.BuildBusy);
        }

        return (KnowledgeEngineeringWork.From(plan, latest?.Id), planning);
    }

    internal static void RequireOrdinarySourcePlan(CodingAssistant.Domain.Planning.PlanningState planning) =>
        RequireOrdinaryKnowledgePlan(planning);

    private static void RequireOrdinaryKnowledgePlan(CodingAssistant.Domain.Planning.PlanningState planning)
    {
        if (planning.Specification!.Content.StartsWith(BoundedSourceDiagnostic.SpecificationPrefix, StringComparison.Ordinal) ||
            planning.Specification.Content.StartsWith(BoundedSourceDiagnostic.PreparationSpecificationPrefix, StringComparison.Ordinal) ||
            planning.RequireCurrentApprovedPlan().Outline.TestStrategy.Contains(BoundedSourceDiagnostic.PreparationMarker, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    public async Task RequireJobAsync(JobContext job, bool queued, DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await KnowledgeContexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        _ = await RequireKnowledgeJobAsync(context, job, queued, now, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public async Task RequireTaskAsync(JobContext job, string workItemId, string workSha256, DateTimeOffset now,
        CancellationToken cancellation)
    {
        await using var context = await KnowledgeContexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var (state, grant) = await RequireKnowledgeJobAsync(context, job, queued: false, now, cancellation);
        if (KnowledgeJobWorkIdentity.EngineeringTask(grant, state, job.Id, workItemId) != workSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        await transaction.CommitAsync(cancellation);
    }

    public async Task CommitAsync(JobContext job, string workItemId, EngineeringResult result, RoleKnowledgeEvidence evidence,
        IAtlasLedger ledger, DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await KnowledgeContexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var (state, grant) = await RequireKnowledgeJobAsync(context, job, queued: false, now, cancellation);
        var work = KnowledgeJobWorkIdentity.EngineeringTask(grant, state, job.Id, workItemId);
        KnowledgeJobWorkIdentity.RequireContext(grant, evidence.Context, work,
            EngineeringRunState.ReferenceFor(state.Run.Id, workItemId), state.SourceFingerprint());
        if (result.QualifiedCandidate is not null || result.ResponseSha256 != evidence.ResponseSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        await EfRoleKnowledgeEvidence.RequireAsync(context, evidence, now, cancellation);
        var next = (await context.AtlasLedger.Where(e => e.RunId == state.Run.Id).MaxAsync(e => (int?)e.Sequence, cancellation) ?? 0) + 1;
        var (before, after) = state.CompleteTask(workItemId, result.Changes, now, result.ResponseSha256, evidence.LeaseId);
        context.ActivityEvents.AddRange(evidence.Activities("EngineeringSource", state.SourceFingerprint(), now));
        await SaveWithLedgerAsync(context, state, ledger.Next(state.Run.Id, next, workItemId, before, after, now),
            ErrorCode.InvalidState, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    private static async Task<(EngineeringRunState State, KnowledgeJobGrant Grant)> RequireKnowledgeJobAsync(
        AppDbContext context, JobContext supplied, bool queued, DateTimeOffset now, CancellationToken cancellation)
    {
        var payload = supplied.Payload<EngineeringRunJob>();
        var project = supplied.ProjectId ?? throw new DomainException(ErrorCode.InvalidState);
        var grant = payload.KnowledgeGrant ?? throw new DomainException(ErrorCode.ApprovalMismatch);
        var job = await context.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == supplied.Id && j.ProjectId == project, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        if (job.Kind != EngineeringService.JobKind || supplied.Kind != job.Kind || job.PayloadJson != supplied.PayloadJson ||
            job.Attempt != supplied.Attempt || job.BindingSha256 != supplied.BindingSha256 || job.BindingSha256 != grant.Digest() ||
            payload.ProjectId != project.Value || payload.BoundedAdmissionSha256 is not null ||
            payload.CoordinationAdmissionSha256 is not null)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var state = await LoadAsync(context, project, HexId.Require(payload.RunId), cancellation);
        state.RequireBinding();
        RequireOrdinaryKnowledgePlan(state.Planning);
        var latest = await context.EngineeringRuns.Where(r => r.ProjectId == project)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).FirstAsync(cancellation);
        if (state.Run.Status != EngineeringRunStatus.Running || state.Run.JobId != job.Id || latest != state.Run.Id)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var work = KnowledgeEngineeringWork.From(state.Planning.RequireCurrentApprovedPlan(), payload.KnowledgePreviousRunId);
        grant.RequireBinding(project, AgentRole.SoftwareEngineer, work.Digest(project), state.Run.Model, grant.ModelDigest, grant.Confirmation());
        await EfKnowledgeJobAdmission.RequireAsync(context, job, state.Run.Id, grant, now, cancellation, queued);
        return (state, grant);
    }
}
