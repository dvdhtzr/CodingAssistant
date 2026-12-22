using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfBehavioralReviewStore
{
    private const string CoverageVersion = "behavioral-coverage-authority-v1";
    private const string CoverageKind = "BehavioralCoverageSealed";
    private const string CoverageReference = "BehavioralCoverageAuthority";

    public async Task<BehavioralCoverageAuthority> SealAsync(ProjectId project, JobId id, CancellationToken cancellation)
    {
        var mappingId = await TransactionAsync(async db =>
            Read(await FindAdvisoryAsync(db, project, id, cancellation)).MappingApprovalId!, cancellation);
        return await WithMappingAsync(project, mappingId, async (db, mapping) =>
        {
            var job = await FindAdvisoryAsync(db, project, id, cancellation);
            var authority = await BuildCoverageAsync(db, project, job, mapping, inspector, defaults, cancellation);
            var saved = await ReadSealAsync(db, project, id, cancellation);
            if (saved is null)
            {
                ActivityLog.Append(db, ActivityEvent.Create(project, CoverageKind, clock.GetUtcNow(),
                    new ActivityDetails(ActivityActor.Host, ReferenceType: CoverageReference, ReferenceId: id.Value,
                        SourceSha256: authority.SourceSha256, PayloadJson: JsonSerializer.Serialize(authority, Json))));
                await db.SaveChangesAsync(cancellation);
            }
            else if (saved != authority)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return authority;
        }, cancellation);
    }

    internal static async Task<BehavioralMappingApprovalView> RequireAdvisoryMappingAsync(AppDbContext db, ProjectId project,
        string runId, JobId id, CancellationToken cancellation)
    {
        var job = await FindAdvisoryAsync(db, project, id, cancellation);
        var binding = Read(job);
        var mapping = await EfBehavioralMappingStore.ReadAsync(db, project, binding.MappingApprovalId!, cancellation)
            ?? throw new DomainException(ErrorCode.BehavioralContractReviewRequired);
        if (mapping.State != "Approved" || mapping.Binding.RunId != runId || binding.Request.RunId != runId)
        {
            throw new DomainException(ErrorCode.BehavioralContractReviewRequired);
        }

        return mapping;
    }

    // Call only within the native ledger's current transaction, using independently inspected
    // driver evidence under the retained native owner lease. Never use the historical delivery view here.
    internal static async Task<ReviewedBehavioralContract> RequireCoverageContractAsync(AppDbContext db,
        IBehavioralContractInspector inspector, IBehavioralAssertionProjector projector, ModelDefaults defaults,
        ProjectId project, string runId, JobId id, BehavioralDriverBinding driver, CancellationToken cancellation)
    {
        var authority = await RequireCoverageAsync(db, inspector, projector, defaults, project, runId, id, driver, cancellation);
        var job = await FindAdvisoryAsync(db, project, id, cancellation);
        var input = await RecaptureAsync(db, inspector, project, job, cancellation);
        return new(id.Value, project.Value, runId, input.ContractSha256, input.EvaluatorSha256, input.Contract,
            authority.AuthoritySha256);
    }

    internal static async Task<BehavioralCoverageReadback?> LatestCoverageHistoryAsync(AppDbContext db,
        IBehavioralContractInspector inspector, IBehavioralAssertionProjector projector, ModelDefaults defaults,
        ProjectId project, string runId, CancellationToken cancellation)
    {
        var jobs = await db.Jobs.Where(j => j.ProjectId == project && j.Kind == BehavioralAdvisoryHandler.JobKind)
            .OrderByDescending(j => j.CreatedUtc).ThenByDescending(j => j.Id).Take(101).ToListAsync(cancellation);
        if (jobs.Count > 100)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        var job = jobs.FirstOrDefault(j => Read(j).Request.RunId == runId);
        if (job is null)
        {
            return null;
        }

        var saved = await ReadSealAsync(db, project, job.Id, cancellation);
        if (saved is null)
        {
            return null;
        }

        try
        {
            var mapping = await RequireAdvisoryMappingAsync(db, project, runId, job.Id, cancellation);
            // Historical saved-evidence comparison only. No process, live Docker observation, or
            // lease acquisition from the read-only delivery path, including while a session is open.
            var current = await RequireCoverageAsync(db, inspector, projector, defaults, project, runId, job.Id,
                mapping.Binding.Driver, cancellation);
            return new(current, true, false);
        }
        catch (DomainException)
        {
            return new(saved, false, false);
        }
    }

    private static async Task<BehavioralCoverageAuthority> RequireCoverageAsync(AppDbContext db,
        IBehavioralContractInspector inspector, IBehavioralAssertionProjector projector, ModelDefaults defaults,
        ProjectId project, string runId, JobId id, BehavioralDriverBinding driver, CancellationToken cancellation)
    {
        var historical = await RequireAdvisoryMappingAsync(db, project, runId, id, cancellation);
        var mapping = await EfBehavioralMappingStore.RequireCurrentAsync(db, project, historical.Id, driver,
            inspector, projector, cancellation);
        var job = await FindAdvisoryAsync(db, project, id, cancellation);
        var current = await BuildCoverageAsync(db, project, job, mapping, inspector, defaults, cancellation);
        var saved = await ReadSealAsync(db, project, id, cancellation);
        if (saved != current)
        {
            throw new DomainException(ErrorCode.BehavioralContractReviewRequired);
        }

        return current;
    }

    private static async Task<BehavioralCoverageAuthority> BuildCoverageAsync(AppDbContext db, ProjectId project, Job job,
        BehavioralMappingApprovalView mapping, IBehavioralContractInspector inspector, ModelDefaults defaults,
        CancellationToken cancellation)
    {
        var view = await AdvisoryViewAsync(db, project, job, mapping, inspector, defaults, cancellation);
        if (!view.ReadyForCoverageIntegration || view.Criteria.Count != mapping.Criteria.Count)
        {
            throw new DomainException(ErrorCode.BehavioralContractReviewRequired);
        }

        var binding = mapping.Binding;
        return new(CoverageVersion, project.Value, binding.RunId, mapping.Id, job.Id.Value, view.BindingSha256,
            binding.SourceSha256, binding.LineageSha256, binding.ContractSha256, binding.Driver.EvaluatorSha256,
            binding.Driver.EvidenceSha256, CanonicalJson.Hash(view.Criteria).Value, view.Criteria.Count);
    }

    private static async Task<BehavioralCoverageAuthority?> ReadSealAsync(AppDbContext db, ProjectId project, JobId id,
        CancellationToken cancellation)
    {
        var rows = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == project &&
            e.ReferenceType == CoverageReference && e.ReferenceId == id.Value).Take(2).ToListAsync(cancellation);
        if (rows.Count == 0)
        {
            return null;
        }

        try
        {
            var row = rows[0];
            var saved = JsonSerializer.Deserialize<BehavioralCoverageAuthority>(row.PayloadJson, Json)
                ?? throw new DomainException(ErrorCode.SourceChanged);
            if (rows.Count != 1 || row.Kind != CoverageKind || row.Actor != ActivityActor.Host ||
                row.Origin != ActivityOrigin.HostObservation || row.Model is not null || row.SourceSha256 != saved.SourceSha256 ||
                saved.Version != CoverageVersion || saved.ProjectId != project.Value || saved.AdvisoryReviewId != id.Value ||
                row.PayloadJson != JsonSerializer.Serialize(saved, Json))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return saved;
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }
}
