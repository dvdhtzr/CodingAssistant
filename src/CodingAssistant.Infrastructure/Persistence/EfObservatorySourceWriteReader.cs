using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Reads existing engineering provenance and source writes; never creates retrospective evidence.</summary>
internal sealed class EfObservatorySourceWriteReader(IDbContextFactory<AppDbContext> contexts) : IObservatorySourceWriteReader
{
    public async Task<ObservatorySourceWrite?> ReadAsync(ProjectId project, string leaseId, CancellationToken cancellation)
    {
        _ = HexId.Require(leaseId);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var row = await (from provenance in context.EngineeringSourceProvenance
                         join run in context.EngineeringRuns on provenance.RunId equals run.Id
                         join sourceWrite in context.EngineeringSourceWrites on provenance.LeaseId equals sourceWrite.LeaseId
                         where run.ProjectId == project && provenance.LeaseId == leaseId && sourceWrite.RunId == run.Id
                         select new { Proof = provenance, Run = run, Write = sourceWrite }).SingleOrDefaultAsync(cancellation);
        if (row is null)
        {
            return null;
        }

        var proof = row.Proof;
        var write = row.Write;
        var lease = await EfInferenceLeaseStore.AcceptedEngineeringLeaseAsync(context, project, leaseId, cancellation);
        if (lease is null || proof.PlanSha256 != row.Run.PlanSha256 || proof.BeforeSourceSha256 != write.BeforeSourceSha256 ||
            proof.AfterSourceSha256 != write.AfterSourceSha256 || lease.SourceSha256 != write.BeforeSourceSha256 ||
            lease.Model != row.Run.Model || lease.ReferenceId != EngineeringRunState.ReferenceFor(row.Run.Id, proof.WorkItemId) ||
            !Sha256Hex.IsValid(proof.PlanSha256) || !Sha256Hex.IsValid(proof.BeforeSourceSha256) ||
            !Sha256Hex.IsValid(proof.AfterSourceSha256) || !Sha256Hex.IsValid(proof.ChangesSha256) ||
            !Sha256Hex.IsValid(lease.ModelDigest) || !Sha256Hex.IsValid(lease.ResponseSha256))
        {
            return null;
        }

        ObservatoryRepairSourceBinding? repair = null;
        if (proof.WorkItemId.StartsWith(EngineeringRunState.RepairWorkPrefix, StringComparison.Ordinal))
        {
            if (row.Run.JobId is not { } jobId)
            {
                return null;
            }

            var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == jobId && j.ProjectId == project &&
                j.Kind == RepairCycleHandler.JobKind, cancellation);
            if (job is null || job.State != JobState.Succeeded)
            {
                return null;
            }

            RepairCycleBinding? binding;
            try
            {
                binding = JsonSerializer.Deserialize<RepairCycleJob>(job.PayloadJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))?.Binding;
            }
            catch (JsonException)
            {
                return null;
            }

            if (binding is null || binding.ProjectId != project.Value || binding.ChildRunId != row.Run.Id ||
                binding.Digest() != job.BindingSha256 || binding.ModelDigest != lease.ModelDigest)
            {
                return null;
            }

            string? lineage;
            try
            {
                lineage = (await EfEngineeringVerificationReader.ReadAsync(context, project, row.Run.Id, cancellation,
                    includeSourceDiagnostic: false)).LineageSha256;
            }
            catch (DomainException)
            {
                return null;
            }

            if (!Sha256Hex.IsValid(lineage))
            {
                return null;
            }

            var staged = binding.StagedProtocol == StagedRepairProtocol.Version;
            int? stage = null;
            if (staged)
            {
                stage = Enumerable.Range(1, binding.AuthorizedPaths.Length)
                    .SingleOrDefault(i => StagedRepairProtocol.WorkItem(binding.ProposalId, i) == proof.WorkItemId);
                if (stage == 0)
                {
                    return null;
                }
            }
            else if (proof.WorkItemId != RepairCycleBinding.WorkItemIdFor(binding.ProposalId))
            {
                return null;
            }

            repair = new(jobId.Value, binding.Digest(), binding.ParentRunId, binding.ParentSourceSha256,
                binding.ParentLineageSha256, lineage!, staged ? "StagedAtomic" : binding.DelegatedOrigin is null
                    ? "Ordinary" : binding.DelegatedOrigin.Lineage is null ? "Delegated" : "Lineage",
                stage, staged ? binding.AuthorizedPaths.Length : null, binding.DelegatedOrigin?.DecisionId,
                binding.DelegatedOrigin?.SessionId, binding.DelegatedOrigin?.AdmissionSha256);
        }

        await transaction.CommitAsync(cancellation);
        return new ObservatorySourceWrite(write.Sequence, row.Run.Id, proof.WorkItemId, leaseId, proof.PlanSha256,
            proof.BeforeSourceSha256, proof.AfterSourceSha256, proof.ChangesSha256, lease.ModelDigest, lease.ResponseSha256)
        {
            Repair = repair,
        };
    }
}
