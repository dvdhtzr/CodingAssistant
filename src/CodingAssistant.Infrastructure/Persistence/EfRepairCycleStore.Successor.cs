using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfRepairCycleStore
{
    internal sealed record StagedSuccessorEvidence(RepairCycleBinding Binding, StagedRepairSuccessor Origin);

    /// <summary>Read only. Prove a single terminal ordinary response-validation failure, with no saved revision.</summary>
    internal static async Task<StagedSuccessorEvidence> CaptureStagedSuccessorAsync(AppDbContext context, ProjectId project,
        JobId failedCycle, CancellationToken cancellation)
    {
        var job = await FindJobAsync(context, project, failedCycle, cancellation);
        var prior = Read(job).Binding;
        if (job.State != JobState.Failed || job.ErrorCode != ErrorCode.ModelOutputRejected.Code ||
            job.Attempt != 1 || job.MaxAttempts != 1 || prior.Digest() != job.BindingSha256 ||
            prior.ProjectId != project.Value || prior.StagedProtocol is not null || prior.Successor is not null ||
            prior.DelegatedOrigin is not null || prior.AuthorizedPaths.Length is < 2 or > 3)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var failed = await EfEngineeringStore.LoadAsync(context, project, prior.ChildRunId, cancellation);
        var parent = await EfEngineeringStore.LoadAsync(context, project, prior.ParentRunId, cancellation);
        var inherited = await context.EngineeringSourceInheritance.AsNoTracking().SingleOrDefaultAsync(
            row => row.RunId == prior.ChildRunId, cancellation);
        if (failed.Run.JobId != failedCycle || failed.Run.Status != EngineeringRunStatus.Failed ||
            failed.Run.Phase != EngineeringRunState.RepairFailedPhase || failed.Run.ErrorCode != job.ErrorCode ||
            failed.Run.Strategy != RepairStrategies.Primary || failed.HasReviewableSource ||
            failed.Run.Model != prior.Model || failed.Run.PlanSha256 != prior.PlanSha256 ||
            failed.Run.SpecificationSha256 != prior.SpecificationSha256 || failed.Run.ArchitectureSha256 != prior.ArchitectureSha256 ||
            inherited is not { Kind: SourceInheritanceKind.Repair } || inherited.ParentRunId != prior.ParentRunId ||
            inherited.SourceSha256 != prior.ParentSourceSha256 || failed.SourceFingerprint() != prior.ParentSourceSha256 ||
            parent.SourceFingerprint() != prior.ParentSourceSha256 ||
            CanonicalJson.Hash(failed.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray()) !=
                CanonicalJson.Hash(parent.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray()) ||
            await context.EngineeringSourceWrites.AnyAsync(row => row.RunId == prior.ChildRunId, cancellation) ||
            await context.EngineeringSourceProvenance.AnyAsync(row => row.RunId == prior.ChildRunId, cancellation) ||
            await context.AtlasLedger.AnyAsync(row => row.RunId == prior.ChildRunId, cancellation) ||
            await context.RepairRechecks.AnyAsync(row => row.ProjectId == project && row.CycleId == failedCycle, cancellation))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        StagedRepairProtocol.RequireEligible(parent.Sources, prior.AuthorizedPaths, parent.Planning.Architecture.StaticWeb);
        var prefix = "engineering:" + prior.ChildRunId + ":";
        var reference = EngineeringRunState.ReferenceFor(prior.ChildRunId, RepairCycleBinding.WorkItemIdFor(prior.ProposalId));
        var leases = await context.InferenceLeases.AsNoTracking()
            .Where(row => row.ProjectId == project && row.ReferenceId.StartsWith(prefix)).Take(4).ToListAsync(cancellation);
        if (leases.Count != 3 || leases.Any(row => row.Role != AgentRole.SoftwareEngineer || row.ReferenceId != reference ||
            row.Model != prior.Model || row.ModelDigest != prior.ModelDigest || row.SourceSha256 != prior.ParentSourceSha256 ||
            row.State != InferenceLeaseState.ResponseAccepted || !Sha256Hex.IsValid(row.ResponseSha256) ||
            row.StartedUtc < failed.Run.CreatedUtc || row.FinishedUtc is null))
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }

        var evidence = CanonicalJson.Hash(new
        {
            job.Id,
            job.BindingSha256,
            job.Attempt,
            job.MaxAttempts,
            job.ErrorCode,
            job.CreatedUtc,
            job.UpdatedUtc,
            Child = failed.Run.Id,
            failed.Run.Phase,
            Source = failed.SourceFingerprint(),
            Files = failed.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray(),
            Leases = leases.OrderBy(row => row.Id, StringComparer.Ordinal).Select(row => new
            {
                row.Id,
                row.ReferenceId,
                row.SourceSha256,
                row.Model,
                row.ModelDigest,
                row.ResponseSha256,
                row.StartedUtc,
                row.FinishedUtc,
            }).ToArray(),
        }).Value;
        return new StagedSuccessorEvidence(prior, new StagedRepairSuccessor(failedCycle.Value, prior.ChildRunId,
            prior.Digest(), evidence));
    }

    /// <summary>Preview the exact retained evidence without creating a job, grant, or inference lease.</summary>
    public Task<StagedSuccessorPreview> PreviewStagedSuccessorAsync(ProjectId project, JobId failedCycle, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var prior = await CaptureStagedSuccessorAsync(context, project, failedCycle, cancellation);
            var binding = prior.Binding;
            if (binding.ChildRunId != await LatestRunIdAsync(context, project, cancellation) ||
                await context.Jobs.CountAsync(job => job.ProjectId == project && job.Kind == RepairCycleHandler.JobKind, cancellation) != 1)
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            var proposal = await context.RepairProposals.AsNoTracking().SingleOrDefaultAsync(row =>
                row.ProjectId == project && row.Id == binding.ProposalId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            if (proposal.SnapshotSha256 != binding.ProposalSha256 || proposal.TriageSha256 != binding.TriageSha256 ||
                proposal.Revision != binding.TriageRevision || proposal.RunId != binding.ParentRunId)
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            var pinned = await PinnedAsync(context, proposal, cancellation);
            var candidates = proposal.CandidatePaths();
            if (proposal.Decisions().Count != pinned.Snapshot.Findings.Count ||
                binding.AuthorizedPaths.Any(path => !candidates.Contains(path, StringComparer.Ordinal)))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            return new StagedSuccessorPreview(project.Value, prior.Origin.FailedCycleId, prior.Origin.FailedChildRunId,
                prior.Origin.FailedBindingSha256, prior.Origin.FailedEvidenceSha256, binding.ParentRunId, binding.ParentSourceSha256,
                binding.ProposalId, binding.ProposalSha256, binding.TriageSha256, binding.TriageRevision, binding.AuthorizedPaths,
                binding.Model, binding.ModelDigest, prior.Origin.Confirmation());
        }, cancellation);

    /// <summary>Recapture immutable failed-sibling evidence for admission, live work and historical lineage readback.</summary>
    internal static async Task RequireStagedSuccessorAsync(AppDbContext context, ProjectId project, RepairCycleBinding binding,
        CancellationToken cancellation)
    {
        if (binding.Successor is not { } origin)
        {
            return;
        }

        if (binding.StagedProtocol != StagedRepairProtocol.Version || binding.DelegatedOrigin is not null ||
            binding.ChildRunId == origin.FailedChildRunId)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var prior = await CaptureStagedSuccessorAsync(context, project, JobId.Parse(origin.FailedCycleId), cancellation);
        if (prior.Origin != origin || (binding with
        {
            ChildRunId = origin.FailedChildRunId,
            StagedProtocol = null,
            Successor = null,
        }).Digest() != prior.Binding.Digest())
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }
}
