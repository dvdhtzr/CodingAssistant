using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

public sealed partial class EngineeringRunState
{
    /// <summary>Phase of a repair child admitted but not yet saved. Its inherited source is not a repair result.</summary>
    public const string RepairPendingPhase = "RepairPending";

    /// <summary>Phase of a repair child whose scoped source was saved with exact inference provenance.</summary>
    public const string RepairSourceGeneratedPhase = "RepairSourceGenerated";

    /// <summary>Phase of a repair child that failed before a valid scoped save. Its source is never reviewable.</summary>
    public const string RepairFailedPhase = "RepairFailed";

    /// <summary>Phase of a repair child stopped by an owner or a restart. Its source is never reviewable.</summary>
    public const string RepairInterruptedPhase = "RepairInterrupted";

    /// <summary>Prefix that marks a repair work item; keeps repair inference references distinct from task references.</summary>
    public const string RepairWorkPrefix = "repair:";

    /// <summary>A repair child that did not complete its scoped save: its inherited source is never a repair result.</summary>
    public static bool IsStoppedRepairPhase(string phase) =>
        phase is RepairPendingPhase or RepairFailedPhase or RepairInterruptedPhase;

    /// <summary>Constructs a source-only repair child. The store must establish current proposal and lineage
    /// authority in the admitting transaction before invoking this method.</summary>
    public static EngineeringRunState AdmitRepair(EngineeringRunState parent, string? latestRunId,
        string expectedSourceSha256, string model, DateTimeOffset now, string strategy = "Primary")
    {
        parent.RequireBinding();
        var source = parent.Run;
        if (latestRunId != source.Id || parent.SourceFingerprint() != expectedSourceSha256)
        {
            throw new DomainException(ErrorCode.StaleSourceRun);
        }

        if (source.Status != EngineeringRunStatus.Generated || !parent.HasReviewableSource ||
            parent.Tasks.Any(t => t.Status != EngineeringTaskStatus.Completed) ||
            parent.Files.Count > EngineeringLimits.MaxDistinctFiles ||
            parent.Files.Sum(f => (long)f.Content.Length) > EngineeringLimits.MaxTotalCharacters ||
            parent.Files.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != parent.Files.Count ||
            parent.Files.Any(f => !SourceRules.IsSafePath(f.Path) || Sha256Hex.Of(f.Content).Value != f.Sha256))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var run = EngineeringRun.Create(source.ProjectId, source.PlanRevision, source.PlanSha256, source.SpecificationVersion,
            source.SpecificationSha256, source.ArchitectureSha256, Inference.ModelName.Require(model), now, RepairPendingPhase, strategy);
        var state = new EngineeringRunState(parent.Planning, run, [], [], []);
        state._added.Add(run);
        foreach (var task in parent.Tasks)
        {
            var copy = EngineeringRunTask.Carried(run.Id, task);
            state._tasks.Add(copy);
            state._added.Add(copy);
        }

        foreach (var file in parent.Files)
        {
            var copy = file.CopyTo(run.Id);
            state._files.Add(copy);
            state._added.Add(copy);
        }

        state._added.Add(EngineeringSourceInheritance.Record(run.Id, source.Id, expectedSourceSha256, SourceInheritanceKind.Repair));
        state.Record("RepairRunAdmitted", "Inherited exact parent source for bounded repair; not tested", now);
        return state;
    }

    /// <summary>
    /// Applies one complete scoped repair atomically. The inference must be the exact accepted lease of this repair
    /// work item, model and source; the caller recaptures durable repair authority in the same transaction.
    /// </summary>
    public (IReadOnlyList<EngineeringSourceFile> Before, IReadOnlyList<EngineeringSourceFile> After) CompleteRepair(
        string repairWorkItemId, string expectedSourceSha256, IReadOnlyList<string> authorizedPaths,
        EngineeringChangeSet changes, AcceptedInference lease, DateTimeOffset now)
    {
        RequireRunning();
        var reference = ReferenceFor(Run.Id, repairWorkItemId);
        if (Run.Phase != RepairPendingPhase || !repairWorkItemId.StartsWith(RepairWorkPrefix, StringComparison.Ordinal) ||
            !HexId.IsValid(repairWorkItemId[RepairWorkPrefix.Length..]) || lease.ReferenceId != reference ||
            lease.Model != Run.Model || lease.SourceSha256 != expectedSourceSha256 ||
            !Sha256Hex.IsValid(lease.ModelDigest) || !Sha256Hex.IsValid(lease.ResponseSha256) || !HexId.IsValid(lease.LeaseId))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        // The lease must be one this run has recorded, and no other lease may prove the same response.
        if (!_inferences.Contains(lease) ||
            _inferences.Count(i => i.ReferenceId == reference && i.Model == Run.Model &&
                i.SourceSha256 == expectedSourceSha256 && i.ResponseSha256 == lease.ResponseSha256) != 1)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var before = Sources;
        var beforeSource = SourceFingerprint();
        var safe = ScopedRepair.Validate(before, expectedSourceSha256, authorizedPaths, changes);
        if ((Planning.Architecture.StaticWeb && !CompleteSourceGuard.Accepts(safe)) ||
            EngineeringSourceQuality.RepairRejection(Planning.RequireCurrentApprovedPlan().Outline,
                Planning.Architecture.StaticWeb, before, safe) is not null)
        {
            throw new DomainException(ErrorCode.StaticValidationFailed);
        }

        foreach (var change in safe.Files)
        {
            Planning.Architecture.ValidateSourcePath(change.Path);
        }

        Planning.Architecture.ValidatePlannedFiles([.. _files.Select(f => f.Path)]);
        foreach (var change in safe.Files)
        {
            var existing = _files.Single(f => f.Path == change.Path);
            existing.Replace(change, existing.WorkItemId, now);
        }

        var after = SourceFingerprint();
        _added.Add(EngineeringSourceProvenance.Record(lease.LeaseId, Run, repairWorkItemId, beforeSource, after,
            CanonicalJson.Hash(safe).Value, now));
        _added.Add(EngineeringSourceWrite.Record(Run.Id, beforeSource, after, lease.LeaseId));
        Run.Move(EngineeringRunStatus.Generated, RepairSourceGeneratedPhase, null, now);
        Record("RepairGenerated", "Scoped repair source saved; independent review and testing required", now);
        return (before, Sources);
    }
}
