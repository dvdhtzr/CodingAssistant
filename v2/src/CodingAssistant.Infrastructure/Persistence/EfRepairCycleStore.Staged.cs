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
    public async Task CompleteStagedAsync(ProjectId project, JobId cycle, string? binding, IReadOnlyList<StagedRepairReply> stages,
        DateTimeOffset now, CancellationToken cancellation)
    {
        await TransactionAsync(async context =>
        {
            var work = await RequireAsync(context, project, cycle, binding, cancellation);
            var stored = work.Binding;
            if (stored.StagedProtocol != StagedRepairProtocol.Version || stored.DelegatedOrigin is not null)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            var paths = StagedRepairProtocol.OrderedPaths(stored.AuthorizedPaths);
            if (stages.Count != paths.Length || !stages.Select(stage => stage.Path).SequenceEqual(paths, StringComparer.Ordinal))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            IReadOnlyList<EngineeringSourceFile> projected = work.Child.Sources;
            var evidence = new List<StagedRepairEvidence>();
            for (var i = 0; i < paths.Length; i++)
            {
                var stage = stages[i];
                var reference = EngineeringRunState.ReferenceFor(stored.ChildRunId, StagedRepairProtocol.WorkItem(stored.ProposalId, i + 1));
                var fingerprint = SourceFingerprints.Of(projected);
                var leases = await context.InferenceLeases.AsNoTracking().Where(lease => lease.ProjectId == project &&
                    lease.Role == AgentRole.SoftwareEngineer && lease.ReferenceId == reference && lease.Model == stored.Model &&
                    lease.ModelDigest == stored.ModelDigest && lease.SourceSha256 == fingerprint &&
                    lease.ResponseSha256 == stage.ResponseSha256 && lease.State == InferenceLeaseState.ResponseAccepted &&
                    lease.StartedUtc >= work.Child.Run.CreatedUtc).Take(2).ToListAsync(cancellation);
                if (leases.Count != 1)
                {
                    throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
                }

                var receipt = leases[0];
                evidence.Add(new StagedRepairEvidence(stage, new AcceptedInference(receipt.Id, receipt.ReferenceId, receipt.Model,
                    receipt.SourceSha256, receipt.ModelDigest!, receipt.ResponseSha256!)));
                projected = StagedRepairProtocol.Project(projected, stage.Path, stage.Changes).Projected;
            }

            var (before, after) = work.Child.CompleteStagedRepair(stored.ProposalId, stored.ParentSourceSha256,
                stored.ModelDigest, stored.AuthorizedPaths, evidence, now);
            var sequence = (await context.AtlasLedger.Where(entry => entry.RunId == stored.ChildRunId)
                .MaxAsync(entry => (int?)entry.Sequence, cancellation) ?? 0) + 1;
            var entry = ledger.Next(stored.ChildRunId, sequence, RepairCycleBinding.WorkItemIdFor(stored.ProposalId), before, after, now);
            cancellation.ThrowIfCancellationRequested();
            await EfEngineeringStore.SaveStagedWithLedgerAsync(context, work.Child, entry, cancellation);
            return true;
        }, cancellation);
    }
}
