using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

/// <summary>Bounded sequential inference. Staged source stays in memory, never in the source store.</summary>
public static class StagedRepairCoordinator
{
    public static async Task<IReadOnlyList<StagedRepairReply>> GenerateAsync(ISoftwareRepairer repairer,
        SoftwareRepairRequest request, RepairCycleBinding binding, CancellationToken cancellation)
    {
        if (binding.StagedProtocol != StagedRepairProtocol.Version || binding.DelegatedOrigin is not null ||
            request.ProjectId.Value != binding.ProjectId || request.Model != binding.Model ||
            request.Plan.PlanSha256 != binding.PlanSha256 || request.Architecture.Sha256 != binding.ArchitectureSha256 ||
            request.RequireCurrentAsync is null || request.ExpectedModelDigest != binding.ModelDigest ||
            SourceFingerprints.Of(request.ExistingFiles) != binding.ParentSourceSha256 ||
            !request.AuthorizedPaths.SequenceEqual(binding.AuthorizedPaths, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        StagedRepairProtocol.RequireEligible(request.ExistingFiles, binding.AuthorizedPaths, request.Architecture.StaticWeb);
        IReadOnlyList<EngineeringSourceFile> projected = request.ExistingFiles;
        var paths = StagedRepairProtocol.OrderedPaths(binding.AuthorizedPaths);
        var replies = new List<StagedRepairReply>();
        foreach (var path in paths)
        {
            cancellation.ThrowIfCancellationRequested();
            await request.RequireCurrentAsync(cancellation);
            var stage = request with
            {
                ExistingFiles = projected,
                AuthorizedPaths = [path],
                StagedPaths = paths,
                ReferenceId = EngineeringRunState.ReferenceFor(binding.ChildRunId,
                    StagedRepairProtocol.WorkItem(binding.ProposalId, replies.Count + 1)),
            };
            var result = await repairer.RepairAsync(stage, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (!Sha256Hex.IsValid(result.ResponseSha256))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            var next = StagedRepairProtocol.Project(projected, path, result.Changes);
            replies.Add(new StagedRepairReply(path, next.Changes, result.ResponseSha256));
            projected = next.Projected;
        }

        await request.RequireCurrentAsync(cancellation);
        StagedRepairProtocol.RequireComplete(request.ExistingFiles, replies.Select(reply => reply.Changes.Files.Single()).ToArray());
        return replies;
    }
}
