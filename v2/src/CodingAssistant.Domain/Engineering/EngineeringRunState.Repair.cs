using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

public sealed partial class EngineeringRunState
{
    /// <summary>Constructs a source-only repair child. The store must establish current proposal and lineage
    /// authority in the admitting transaction before invoking this method.</summary>
    public static EngineeringRunState AdmitRepair(EngineeringRunState parent, string? latestRunId,
        string expectedSourceSha256, string model, DateTimeOffset now)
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
            source.SpecificationSha256, source.ArchitectureSha256, Inference.ModelName.Require(model), now, "RepairPending");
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

    /// <summary>Applies one complete scoped repair atomically at the store boundary. The caller must recapture
    /// durable authorization and the exact accepted lease before invoking this method.</summary>
    public (IReadOnlyList<EngineeringSourceFile> Before, IReadOnlyList<EngineeringSourceFile> After) CompleteRepair(
        string workItemId, string expectedSourceSha256, IReadOnlyList<string> authorizedPaths,
        EngineeringChangeSet changes, string leaseId, string modelDigest, string responseSha256, DateTimeOffset now)
    {
        RequireRunning();
        if (Run.Phase != "RepairPending" || !_tasks.Any(t => t.WorkItemId == workItemId) ||
            !HexId.IsValid(leaseId) || !Sha256Hex.IsValid(modelDigest) || !Sha256Hex.IsValid(responseSha256))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var before = Sources;
        var safe = ScopedRepair.Validate(before, expectedSourceSha256, authorizedPaths, changes);
        if (_inferences.Count(i => i.ReferenceId == ReferenceFor(Run.Id, workItemId) && i.Model == Run.Model &&
            i.SourceSha256 == expectedSourceSha256 && i.ResponseSha256 == responseSha256) != 1 ||
            !_inferences.Any(i => i.LeaseId == leaseId && i.ReferenceId == ReferenceFor(Run.Id, workItemId) &&
                i.Model == Run.Model && i.SourceSha256 == expectedSourceSha256 && i.ModelDigest == modelDigest &&
                i.ResponseSha256 == responseSha256))
        {
            throw new DomainException(ErrorCode.InvalidState);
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

        RecordWrite(workItemId, safe, expectedSourceSha256, responseSha256, now);
        Run.Move(EngineeringRunStatus.Generated, "RepairSourceGenerated", null, now);
        Record("RepairGenerated", "Scoped repair source saved; independent review and testing required", now);
        return (before, Sources);
    }
}
