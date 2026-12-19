using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

public sealed partial class EngineeringRunState
{
    /// <summary>Prevalidate every stage and lease before changing any source. Store commits all rows in one transaction.</summary>
    public (IReadOnlyList<EngineeringSourceFile> Before, IReadOnlyList<EngineeringSourceFile> After) CompleteStagedRepair(
        string proposalId, string expectedSource, string modelDigest, IReadOnlyList<string> authorizedPaths,
        IReadOnlyList<StagedRepairEvidence> stages, DateTimeOffset now)
    {
        RequireRunning();
        if (Run.Phase != RepairPendingPhase || SourceFingerprint() != expectedSource || !Sha256Hex.IsValid(modelDigest))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var before = Sources;
        StagedRepairProtocol.RequireEligible(before, authorizedPaths, Planning.Architecture.StaticWeb);
        var paths = StagedRepairProtocol.OrderedPaths(authorizedPaths);
        if (stages.Count != paths.Length || !stages.Select(stage => stage.Reply.Path).SequenceEqual(paths, StringComparer.Ordinal) ||
            stages.Select(stage => stage.Lease.LeaseId).Distinct(StringComparer.Ordinal).Count() != stages.Count)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        IReadOnlyList<EngineeringSourceFile> projected = before;
        var prepared = new List<(EngineeringFileChange Change, string Work, AcceptedInference Lease, string Before, string After)>();
        for (var i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            var work = StagedRepairProtocol.WorkItem(proposalId, i + 1);
            var fingerprint = SourceFingerprints.Of(projected);
            var lease = stage.Lease;
            if (!_inferences.Contains(lease) || !HexId.IsValid(lease.LeaseId) || lease.Model != Run.Model ||
                lease.ModelDigest != modelDigest || lease.ReferenceId != ReferenceFor(Run.Id, work) ||
                lease.SourceSha256 != fingerprint || !Sha256Hex.IsValid(lease.ResponseSha256) ||
                lease.ResponseSha256 != stage.Reply.ResponseSha256 ||
                _inferences.Count(item => item.ReferenceId == lease.ReferenceId && item.Model == lease.Model &&
                    item.SourceSha256 == fingerprint && item.ResponseSha256 == lease.ResponseSha256) != 1)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            var next = StagedRepairProtocol.Project(projected, paths[i], stage.Reply.Changes);
            var change = next.Changes.Files.Single();
            Planning.Architecture.ValidateSourcePath(change.Path);
            prepared.Add((change, work, lease, fingerprint, SourceFingerprints.Of(next.Projected)));
            projected = next.Projected;
        }

        Planning.Architecture.ValidatePlannedFiles([.. _files.Select(file => file.Path)]);
        var replacements = prepared.Select(stage => stage.Change).ToArray();
        StagedRepairProtocol.RequireComplete(before, replacements);
        if (EngineeringSourceQuality.RepairRejection(Planning.RequireCurrentApprovedPlan().Outline,
            Planning.Architecture.StaticWeb, before, new EngineeringChangeSet("Complete staged repair", replacements, [])) is not null)
        {
            throw new DomainException(ErrorCode.StaticValidationFailed);
        }

        foreach (var stage in prepared)
        {
            var existing = _files.Single(file => file.Path == stage.Change.Path);
            existing.Replace(stage.Change, existing.WorkItemId, now);
            _added.Add(EngineeringSourceProvenance.Record(stage.Lease.LeaseId, Run, stage.Work, stage.Before, stage.After,
                StagedRepairProtocol.ChangeDigest(stage.Change), now));
            _added.Add(EngineeringSourceWrite.Record(Run.Id, stage.Before, stage.After, stage.Lease.LeaseId));
        }

        Run.Move(EngineeringRunStatus.Generated, RepairSourceGeneratedPhase, null, now);
        Record("RepairGenerated", "Staged repair source saved atomically; independent review and testing required", now);
        return (before, Sources);
    }
}
