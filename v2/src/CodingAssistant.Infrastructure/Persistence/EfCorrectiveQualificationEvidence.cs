using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Exact readback of D11 initial admission and its existing durable corrective lineage.
/// No model calls, source writes, mapping approval or execution.</summary>
internal static class EfCorrectiveQualificationEvidence
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static readonly string[] AllowedPaths = ["app.js", "index.html", "styles.css"];

    private sealed record Admission(BoundedGenerationAdmission Grant, string RunId);

    internal static async Task<(BoundedGenerationAdmission Grant, string RunId)> RequireInitialAsync(
        AppDbContext db, ProjectId project, EngineeringRunState state, CancellationToken cancellation)
    {
        var rows = await db.ActivityEvents.AsNoTracking().Where(row => row.ProjectId == project &&
            row.Kind == "BoundedGenerationAdmitted" && row.ReferenceType == "BoundedGeneration").Take(2).ToArrayAsync(cancellation);
        if (rows.Length != 1 || !BoundedSourceDiagnostic.CorrectiveProfile(state) ||
            rows[0].Actor != ActivityActor.Host || rows[0].Origin != ActivityOrigin.HostObservation ||
            JsonSerializer.Deserialize<Admission>(rows[0].PayloadJson!, Json) is not { Grant: { } grant } admission ||
            rows[0].ReferenceId != admission.RunId || grant.DraftSha256 != BoundedSourceDiagnostic.CorrectiveDraftSha256 ||
            grant.ProjectId != project.Value || grant.PlanSha256 != state.Run.PlanSha256 || grant.Model != state.Run.Model ||
            grant.Scenario is not ("positive" or "negative-history-persistence") ||
            grant.RequestId != Sha256Hex.Of(grant.DraftSha256 + ":" + grant.Scenario).Value[..32] ||
            !Sha256Hex.IsValid(grant.CommissionBindingSha256))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var projectRow = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == project, cancellation);
        var root = await db.EngineeringRuns.AsNoTracking().SingleAsync(row => row.ProjectId == project && row.Id == admission.RunId, cancellation);
        if (projectRow.RequestId != grant.RequestId || root.JobId is not { } jobId ||
            root.Status != EngineeringRunStatus.Generated || root.PlanSha256 != grant.PlanSha256 || root.Model != grant.Model)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var job = await db.Jobs.AsNoTracking().SingleAsync(row => row.Id == jobId && row.ProjectId == project, cancellation);
        if (job.Kind != EngineeringService.JobKind || job.State != JobState.Succeeded || job.Attempt != 1 ||
            JsonSerializer.Deserialize<EngineeringRunJob>(job.PayloadJson, Json) is not { } payload ||
            payload.ProjectId != project.Value || payload.RunId != root.Id || payload.BoundedAdmissionSha256 != grant.Digest())
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        return (grant, root.Id);
    }

    internal static void RequireScope(LineageRepairAuthorization authority, BoundedGenerationAdmission grant,
        string root, string plan)
    {
        var scope = authority.Approval().Scope;
        authority.RequireActive();
        if (grant.Scenario != "positive" || authority.ProjectId.Value != grant.ProjectId ||
            scope.Root.Source.RunId != root || scope.Root.Source.PlanSha256 != plan ||
            scope.MaxAdmissions is < 1 or > 2 || scope.AllowInScopeAdditionalConcerns ||
            scope.Root.AllowedPaths.Any(path => !AllowedPaths.Contains(path, StringComparer.Ordinal)))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    internal static async Task<bool> HasFinalAdmissionAsync(AppDbContext db, ProjectId project, VerificationSource source,
        BoundedSourceDiagnosticReceipt receipt, CancellationToken cancellation)
    {
        try
        {
            if (!source.LatestSource || !Sha256Hex.IsValid(source.LineageSha256))
            {
                return false;
            }

            var (grant, root) = await RequireInitialAsync(db, project, source.State, cancellation);
            if (grant.CommissionBindingSha256 != receipt.CommissionBindingSha256)
            {
                return false;
            }

            var repairJobs = await db.Jobs.AsNoTracking().CountAsync(row => row.ProjectId == project &&
                row.Kind == RepairCycleHandler.JobKind, cancellation);
            var runs = await db.EngineeringRuns.AsNoTracking().CountAsync(row => row.ProjectId == project, cancellation);
            if (source.State.Run.Id == root)
            {
                return repairJobs == 0 && runs == 1;
            }

            if (grant.Scenario != "positive" || repairJobs is < 1 or > 2 || runs != repairJobs + 1)
            {
                return false;
            }

            var authorities = await db.LineageRepairAuthorizations.AsNoTracking().Where(row => row.ProjectId == project)
                .ToArrayAsync(cancellation);
            var consumed = authorities.Where(row => row.Admissions().Count != 0).ToArray();
            if (consumed.Length != 1)
            {
                return false;
            }

            var authority = consumed[0];
            RequireScope(authority, grant, root, receipt.PlanSha256);
            var entries = authority.Admissions();
            if (entries.Count != repairJobs || entries[^1].ChildRunId != source.State.Run.Id)
            {
                return false;
            }

            var cycles = await LineageRepairEvidence.ReadCyclesAsync(db, authority, cancellation);
            var approval = authority.Approval();
            var decision = LineageConvergence.Evaluate(approval.Scope, approval.Scope.Digest(), approval.InitialConcerns, cycles);
            return decision.State == "StaticConcernsAddressed" && decision.OpenConcerns.Count == 0 &&
                decision.Current.RunId == source.State.Run.Id && decision.Current.SourceSha256 == receipt.SourceSha256 &&
                decision.Current.LineageSha256 == receipt.LineageSha256 &&
                cycles.All(cycle => cycle.State == JobState.Succeeded && cycle.RecheckState == JobState.Succeeded);
        }
        catch (Exception error) when (error is DomainException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }
}
