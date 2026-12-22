using System.Text;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Durable single-use admission marker within the owning job's transaction.
/// Never writes the job or confers the canonical work authority.</summary>
internal static class EfKnowledgeJobAdmission
{
    internal const string Kind = "RoleKnowledgeJobAdmitted";
    private const string ReferenceType = "RoleKnowledgeJob";

    internal static async Task RequireOrdinaryResumeAsync(AppDbContext context, EngineeringRun run,
        CancellationToken cancellation)
    {
        // The marker survives cancellation, interruption, revocation and a lost response.
        // Its run ID is a validated host-generated hex ID in canonical JSON.
        var marker = "\"runId\":\"" + run.Id + "\"";
        if (await context.ActivityEvents.AnyAsync(e => e.ProjectId == run.ProjectId &&
            e.Kind == Kind && e.ReferenceType == ReferenceType && e.PayloadJson.Contains(marker) &&
            e.PayloadJson.Contains("\"kind\":\"engineering.run\""), cancellation))
        {
            throw new DomainException(ErrorCode.ResumeNotAvailable);
        }

        if (run.JobId is { } jobId)
        {
            var job = await context.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId &&
                j.ProjectId == run.ProjectId, cancellation);
            if (job is null || job.BindingSha256 != run.PlanSha256)
            {
                throw new DomainException(ErrorCode.ResumeNotAvailable);
            }
        }
    }

    internal static async Task AddAsync(AppDbContext context, Job job, string runId, KnowledgeJobGrant grant,
        string? confirmation, DateTimeOffset now, CancellationToken cancellation)
    {
        if (context.Database.CurrentTransaction is null || job.ProjectId is not { } project ||
            grant.ProjectId != project.Value || job.State != JobState.Queued || job.Attempt != 0 ||
            job.MaxAttempts != 1 || confirmation != grant.Confirmation() ||
            !HexId.IsValid(runId))
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        if (await context.ActivityEvents.AnyAsync(e => e.ProjectId == project && e.Kind == Kind &&
            e.ReferenceType == ReferenceType && e.ReferenceId == grant.RequestId, cancellation))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await RequireSourcesAsync(context, project, grant, now, cancellation);
        ActivityLog.Append(context, ActivityEvent.Create(project, Kind, now,
            new ActivityDetails(ActivityActor.HumanOwner, ReferenceType: ReferenceType, ReferenceId: grant.RequestId,
                SourceSha256: grant.Digest(), Model: grant.Model, PayloadJson: Payload(job, runId, grant))));
    }

    internal static async Task RequireAsync(AppDbContext context, Job job, string runId, KnowledgeJobGrant grant,
        DateTimeOffset now, CancellationToken cancellation, bool queued = false)
    {
        if (job.ProjectId is not { } project || grant.ProjectId != project.Value || job.MaxAttempts != 1 ||
            (queued ? job.State != JobState.Queued || job.Attempt != 0 : job.State != JobState.Running || job.Attempt != 1))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await RequireMarkerAsync(context, job, runId, grant, cancellation);
        await RequireSourcesAsync(context, project, grant, now, cancellation);
    }

    internal static async Task RequireHistoricalAsync(AppDbContext context, Job job, string runId,
        KnowledgeJobGrant grant, CancellationToken cancellation)
    {
        if (job.State is not (JobState.Running or JobState.Succeeded) || job.Attempt != 1 || job.MaxAttempts != 1)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await RequireMarkerAsync(context, job, runId, grant, cancellation);
    }

    private static async Task RequireMarkerAsync(AppDbContext context, Job job, string runId, KnowledgeJobGrant grant,
        CancellationToken cancellation)
    {
        if (job.ProjectId is not { } project || grant.ProjectId != project.Value)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var digest = grant.Digest();
        var payload = Payload(job, runId, grant);
        var rows = await context.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == project && e.Kind == Kind &&
            e.ReferenceType == ReferenceType && e.ReferenceId == grant.RequestId).Take(2).ToListAsync(cancellation);
        if (rows.Count != 1 || rows[0].Actor != ActivityActor.HumanOwner || rows[0].Origin != ActivityOrigin.HostObservation ||
            rows[0].SourceSha256 != digest || rows[0].Model != grant.Model || rows[0].PayloadJson != payload)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

    }

    private static async Task RequireSourcesAsync(AppDbContext context, ProjectId project, KnowledgeJobGrant grant,
        DateTimeOffset now, CancellationToken cancellation)
    {
        var sources = await EfKnowledgeRetrievalStore.ReadSelectedAsync(context, project,
            KnowledgeJobPreparation.Selections(grant), cancellation, now, grant.Purpose);
        grant.RequireSources(project, sources, now);
    }

    internal static string Payload(Job job, string runId, KnowledgeJobGrant grant) =>
        Encoding.UTF8.GetString(CanonicalJson.Serialize(new
        {
            protocol = "codingassistant-role-knowledge-job-admission-v1",
            jobId = job.Id.Value,
            job.Kind,
            job.BindingSha256,
            runId,
            grant.Role,
            grant.WorkSha256,
            grantSha256 = grant.Digest(),
        }));
}
