using System.Text.Json;
using CodingAssistant.Application.Engineering;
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
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var work = await PrepareKnowledgeAsync(context, projectId, planRevision, planSha256, cancellation);
        await transaction.CommitAsync(cancellation);
        return work.Work;
    }

    public async Task<EngineeringRunState> AdmitAsync(ProjectId projectId, KnowledgeEngineeringWork work,
        KnowledgeJobGrant grant, string? confirmation, DateTimeOffset now, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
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
            Sha256Hex.Parse(state.Run.PlanSha256), 1, now);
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
        var planning = await EfPlanningStore.LoadAsync(context, projectId, cancellation);
        var plan = planning.RequireCurrentApprovedPlan();
        if (plan.Revision != planRevision || plan.PlanSha256 != planSha256)
        {
            throw new DomainException(ErrorCode.StaleImplementationPlan);
        }

        if (planning.Specification!.Content.StartsWith(BoundedSourceDiagnostic.SpecificationPrefix, StringComparison.Ordinal) ||
            planning.Specification.Content.StartsWith(BoundedSourceDiagnostic.PreparationSpecificationPrefix, StringComparison.Ordinal) ||
            plan.Outline.TestStrategy.Contains(BoundedSourceDiagnostic.PreparationMarker, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var latest = await context.EngineeringRuns.Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellation);
        if (latest?.Status == EngineeringRunStatus.Running)
        {
            throw new DomainException(ErrorCode.BuildBusy);
        }

        return (KnowledgeEngineeringWork.From(plan, latest?.Id), planning);
    }
}
