using System.Text;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

/// <summary>
/// One engineering run with its tasks, receipts and files, checked against the project's planning state
/// (v1 <c>EngineeringRunStore</c>). One task at a time, in plan order; every source save, receipt and activity
/// is committed together. No step executes, compiles or tests anything.
/// </summary>
public sealed partial class EngineeringRunState
{
    /// <summary>The only rejection categories a receipt may name (v1 allowlist for initial generation).</summary>
    public static readonly IReadOnlySet<string> RejectionCategories = new HashSet<string>(StringComparer.Ordinal)
    {
        "EMPTY_RESPONSE", "OUTPUT_TOO_LONG", "ROOT_SHAPE", "EXTRA_FIELDS", "SUMMARY", "FILES_COUNT", "FILE_SHAPE",
        "FILE_EXTRA_FIELDS", "FILE_PATH", "FILE_PURPOSE", "FILE_CONTENT", "VERIFICATION_NOTES", "SOURCE_SYNTAX",
        "SOURCE_CONTRACT", "JSON_SYNTAX", "STATIC_WEB_PATH", "STATIC_WEB_ENTRY", "OUTPUT_TRUNCATED",
        "MODEL_THINKING_ONLY", "EMPTY_OR_INVALID_RESPONSE", StaticWebTaskAssetContract.RejectionCategory, CompleteSourceGuard.RejectionCategory, "REPAIR_SCOPE",
        TaskSourceContract.RejectionCategory,
    };

    private readonly List<EngineeringRunTask> _tasks;
    private readonly List<EngineeringRunEvent> _events;
    private readonly List<EngineeringRunFile> _files;
    private readonly List<object> _added = [];
    private readonly List<ActivityEvent> _activity = [];

    private readonly List<AcceptedInference> _inferences;

    public EngineeringRunState(PlanningState planning, EngineeringRun run, IEnumerable<EngineeringRunTask> tasks,
        IEnumerable<EngineeringRunEvent> events, IEnumerable<EngineeringRunFile> files,
        IEnumerable<AcceptedInference>? inferences = null)
    {
        Planning = planning;
        Run = run;
        _inferences = [.. inferences ?? []];
        _tasks = [.. tasks.OrderBy(t => t.Ordinal)];
        _events = [.. events.OrderBy(e => e.Sequence)];
        _files = [.. files.OrderBy(f => f.Path, StringComparer.Ordinal)];
    }

    public PlanningState Planning { get; }

    public EngineeringRun Run { get; }

    public IReadOnlyList<EngineeringRunTask> Tasks => _tasks;

    public IReadOnlyList<EngineeringRunEvent> Events => _events;

    public IReadOnlyList<EngineeringRunFile> Files => _files;

    public IReadOnlyList<EngineeringSourceFile> Sources => [.. _files.Select(f => f.AsSource())];

    /// <summary>New entities created by the last change, for the store to insert.</summary>
    public IReadOnlyList<object> Added => _added;

    /// <summary>Activity to save with the last change.</summary>
    public IReadOnlyList<ActivityEvent> Activity => _activity;

    /// <summary>
    /// Source can be reviewed or downloaded once the run has stopped with at least one file. A repair child that did
    /// not complete a scoped save only carries its inherited parent source, so it is never reviewable.
    /// </summary>
    public bool HasReviewableSource => _files.Count > 0 && Run.Status != EngineeringRunStatus.Running &&
        !IsStoppedRepairPhase(Run.Phase);

    /// <summary>Admits a new run for the current approved plan. The store enforces one running run per project.</summary>
    public static EngineeringRunState Admit(PlanningState planning, string model, DateTimeOffset now)
    {
        var plan = planning.RequireCurrentApprovedPlan();
        var run = EngineeringRun.Create(planning.ProjectId, plan.Revision, plan.PlanSha256, plan.SpecificationVersion,
            plan.SpecificationSha256, plan.ArchitectureSha256, Inference.ModelName.Require(model), now);
        var state = new EngineeringRunState(planning, run, [], [], []);
        state._added.Add(run);
        foreach (var (item, ordinal) in plan.Outline.Tasks.Select((t, i) => (t, i)))
        {
            var task = EngineeringRunTask.Pending(run.Id, item.Id, ordinal, item.Title);
            state._tasks.Add(task);
            state._added.Add(task);
        }

        state.Record("EngineeringRunAdmitted",
            $"Owner-approved plan v{plan.Revision} assigned to SoftwareEngineer; unverified source only", now);
        return state;
    }

    /// <summary>The inference reference of one task of a run; leases with it can prove a save's provenance.</summary>
    public static string ReferenceFor(string runId, string workItemId) => $"engineering:{runId}:{workItemId}";

    public void AttachJob(JobId jobId) => Run.AttachJob(jobId);

    /// <summary>The run's plan, specification and architecture are still the ones in force (v1 <c>RequireBinding</c>).</summary>
    public void RequireBinding()
    {
        if (Planning.LatestPlan is not { Status: ImplementationPlanStatus.Approved } plan ||
            plan.Revision != Run.PlanRevision || plan.PlanSha256 != Run.PlanSha256)
        {
            throw new DomainException(ErrorCode.StaleImplementationPlan);
        }

        if (Planning.Specification is not { Status: Discovery.SpecificationStatus.Approved } spec ||
            spec.Version != Run.SpecificationVersion || spec.Sha256 != Run.SpecificationSha256)
        {
            throw new DomainException(ErrorCode.SpecificationConflict);
        }

        if (Planning.Architecture is not { Ready: true } binding || binding.Sha256 != Run.ArchitectureSha256)
        {
            throw new DomainException(ErrorCode.ArchitectureConflict);
        }
    }

    /// <summary>The first task not yet completed, or null when all are.</summary>
    public EngineeringRunTask? NextTask => _tasks.FirstOrDefault(t => t.Status != EngineeringTaskStatus.Completed);

    public void StartTask(string workItemId, DateTimeOffset now)
    {
        RequireRunning();
        var task = _tasks.SingleOrDefault(t => t.WorkItemId == workItemId && t.Status == EngineeringTaskStatus.Pending);
        if (task is null || _tasks.Any(t => t.Ordinal < task.Ordinal && t.Status != EngineeringTaskStatus.Completed))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        task.Status = EngineeringTaskStatus.Running;
        task.StartedUtc = now;
        Record("EngineeringTaskStarted", "SoftwareEngineer received approved task " + workItemId, now, activity: false);
        Message(workItemId, completed: false, now);
    }

    public void RecordOutputRejection(string workItemId, int attempt, string category, DateTimeOffset now)
    {
        if (attempt is < 1 or > 3 || !RejectionCategories.Contains(category))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        RequireRunningTask(workItemId);
        var previous = _events.Count(e => e.Kind == "EngineerOutputRejected" &&
            e.Detail.StartsWith(workItemId + ":", StringComparison.Ordinal));
        if (previous + 1 != attempt)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        Record("EngineerOutputRejected",
            $"{workItemId}: attempt {attempt}/3, category {category}; no source saved for this attempt", now);
    }

    /// <summary>Records a host-verified read-only atlas lookup: tool name, revision prefix and count only.</summary>
    public void RecordAtlasInspection(string workItemId, string name, string sourceRevision, int resultCount, DateTimeOffset now)
    {
        if (name is not ("atlas.find_symbols" or "atlas.get_relationships" or "atlas.source_excerpt") ||
            resultCount is < 0 or > 16 || !Sha256Hex.IsValid(sourceRevision))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        RequireRunningTask(workItemId);
        Record("EngineerAtlasInspected",
            $"SoftwareEngineer used {name} on accepted source revision {sourceRevision[..12]} ({resultCount} results)", now);
    }

    /// <summary>
    /// Saves a task's complete file replacements and completes it. Returns the files before and after, for the
    /// atlas ledger written in the same transaction.
    /// </summary>
    public (IReadOnlyList<EngineeringSourceFile> Before, IReadOnlyList<EngineeringSourceFile> After) CompleteTask(
        string workItemId, EngineeringChangeSet changes, DateTimeOffset now, string? responseSha256 = null,
        string? exactLeaseId = null)
    {
        var safe = ChangeSetRules.Validate(changes);
        var task = RequireRunningTask(workItemId);
        if (exactLeaseId is not null && !_inferences.Any(i => i.LeaseId == exactLeaseId &&
            i.ReferenceId == ReferenceFor(Run.Id, workItemId) && i.Model == Run.Model &&
            i.SourceSha256 == SourceFingerprint() && i.ResponseSha256 == responseSha256))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var sizes = _files.ToDictionary(f => f.Path, f => f.Content.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var file in safe.Files)
        {
            Planning.Architecture.ValidateSourcePath(file.Path);
            sizes[file.Path] = file.Content.Length;
        }

        if (sizes.Count > EngineeringLimits.MaxDistinctFiles || sizes.Values.Sum() > EngineeringLimits.MaxTotalCharacters)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        var before = Sources;
        if (Planning.Architecture.StaticWeb && StaticWebTaskAssetContract.Enabled(Planning.RequireCurrentApprovedPlan().Outline) &&
            (!StaticWebTaskAssetContract.Accepts(before, safe) || !CompleteSourceGuard.Accepts(safe)))
        {
            throw new DomainException(ErrorCode.StaticValidationFailed);
        }

        if (TaskSourceContract.Rejection(Planning.RequireCurrentApprovedPlan().Outline, workItemId,
            Planning.Architecture.StaticWeb, before, safe) is not null ||
            EngineeringSourceQuality.InitialRejection(Planning.RequireCurrentApprovedPlan().Outline, workItemId,
                Planning.Architecture.StaticWeb, before, safe) is not null)
        {
            throw new DomainException(ErrorCode.StaticValidationFailed);
        }

        var beforeSource = SourceFingerprint();
        foreach (var change in safe.Files)
        {
            if (_files.SingleOrDefault(f => string.Equals(f.Path, change.Path, StringComparison.OrdinalIgnoreCase)) is { } existing)
            {
                existing.Replace(change, workItemId, now);
            }
            else
            {
                var file = EngineeringRunFile.Create(Run.Id, change, workItemId, now);
                _files.Add(file);
                _added.Add(file);
            }
        }

        _files.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        RecordWrite(workItemId, safe, beforeSource, responseSha256, now, exactLeaseId);
        task.Status = EngineeringTaskStatus.Completed;
        task.Summary = safe.Summary;
        task.CompletedUtc = now;
        Run.SetPhase("Saved:" + workItemId, now);
        Record("EngineeringTaskCompleted",
            $"{workItemId}: {safe.Files.Count} complete source file replacement(s) persisted (not tested)", now, activity: false);
        Message(workItemId, completed: true, now);
        return (before, Sources);
    }

    /// <summary>Concludes a running run. Success needs every task completed and a valid file set.</summary>
    public void Finish(bool success, string? reason, DateTimeOffset now)
    {
        if (Run.Status != EngineeringRunStatus.Running)
        {
            return; // Already cancelled, interrupted or concluded.
        }

        if (success)
        {
            if (Run.Phase == "RepairPending")
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            RequireBinding();
            if (_tasks.Any(t => t.Status != EngineeringTaskStatus.Completed))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            if (_files.Count == 0)
            {
                throw new DomainException(ErrorCode.InvalidProjectPlan);
            }

            Planning.Architecture.ValidatePlannedFiles([.. _files.Select(f => f.Path)]);
        }
        else
        {
            SetRunningTasks(EngineeringTaskStatus.Failed);
        }

        var failedPhase = Run.Phase == RepairPendingPhase ? RepairFailedPhase : "Failed";
        Run.Move(success ? EngineeringRunStatus.Generated : EngineeringRunStatus.Failed,
            success ? "SourceOnlyGenerated" : failedPhase, reason, now);
        Record(success ? "EngineeringRunCompleted" : "EngineeringRunFailed",
            success ? "All planned tasks saved as unverified source, not executed"
                : "Stopped safely: " + (reason ?? "GENERATION_FAILED"), now);
    }

    /// <summary>Stops a running run: by the owner, or because the app restarted.</summary>
    public void Interrupt(bool restart, DateTimeOffset now)
    {
        if (Run.Status != EngineeringRunStatus.Running)
        {
            return;
        }

        SetRunningTasks(EngineeringTaskStatus.Interrupted);
        var phase = Run.Phase == RepairPendingPhase ? RepairInterruptedPhase
            : restart ? "RestartInterrupted" : "Interrupted";
        Run.Move(EngineeringRunStatus.Interrupted, phase, restart ? "PROCESS_INTERRUPTED" : "OWNER_CANCELLED", now);
        Record("EngineeringRunInterrupted", restart
            ? "PROCESS_INTERRUPTED: app restarted while generation was active; completed source remains saved"
            : "Owner stopped unverified source generation", now);
    }

    /// <summary>Hash of the run's (path, file hash) pairs, as independent QA computes it (v1 <c>SourceFingerprint</c>).</summary>
    public string SourceFingerprint() => SourceFingerprints.OfAny(Sources);

    /// <summary>The saved source as UTF-8 files for a ZIP download; only once the run has stopped.</summary>
    public IReadOnlyList<(string Path, byte[] Content)> DownloadableFiles() =>
        HasReviewableSource
            ? [.. _files.Select(f => (SourceRules.SafePath(f.Path), Encoding.UTF8.GetBytes(f.Content)))]
            : throw new DomainException(ErrorCode.BuildNotComplete);

    /// <summary>
    /// Records the save; binds it to the accepted inference that produced it when the lease proves it: same run and
    /// task, same model, the source the model saw, and the exact accepted response (v1 source provenance).
    /// </summary>
    private void RecordWrite(string workItemId, EngineeringChangeSet changes, string before, string? responseSha256, DateTimeOffset now,
        string? exactLeaseId = null)
    {
        var after = SourceFingerprint();
        var reference = ReferenceFor(Run.Id, workItemId);
        var lease = responseSha256 is null ? null : _inferences.LastOrDefault(i => i.ReferenceId == reference &&
            i.Model == Run.Model && i.SourceSha256 == before && i.ResponseSha256 == responseSha256 &&
            (exactLeaseId is null || i.LeaseId == exactLeaseId));
        if (lease is not null)
        {
            _added.Add(EngineeringSourceProvenance.Record(lease.LeaseId, Run, workItemId, before, after,
                CanonicalJson.Hash(changes).Value, now));
        }

        _added.Add(EngineeringSourceWrite.Record(Run.Id, before, after, lease?.LeaseId));
    }

    private void RequireRunning()
    {
        if (Run.Status != EngineeringRunStatus.Running)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        RequireBinding();
    }

    private EngineeringRunTask RequireRunningTask(string workItemId)
    {
        RequireRunning();
        return _tasks.SingleOrDefault(t => t.WorkItemId == workItemId && t.Status == EngineeringTaskStatus.Running)
            ?? throw new DomainException(ErrorCode.InvalidState);
    }

    private void SetRunningTasks(EngineeringTaskStatus status)
    {
        foreach (var task in _tasks.Where(t => t.Status == EngineeringTaskStatus.Running))
        {
            task.Status = status;
        }
    }

    private void Message(string workItemId, bool completed, DateTimeOffset now)
    {
        RequireBinding();
        var source = SourceFingerprint();
        var message = EngineeringMessage.Record(Run, workItemId, completed, source, now);
        _added.Add(message);
        _activity.Add(ActivityEvent.Create(Run.ProjectId, completed ? "TaskCompleted" : "TaskAssignment", now,
            new ActivityDetails(ActivityActorOf(message.From), ActivityActorOf(message.To), "EngineeringMessage", Run.Id,
                SourceSha256: source, Model: Run.Model)));
    }

    private void Record(string kind, string detail, DateTimeOffset now, bool activity = true)
    {
        var entry = EngineeringRunEvent.Create(Run.Id, (_events.Count == 0 ? 0 : _events[^1].Sequence) + 1, kind, detail, now);
        _events.Add(entry);
        _added.Add(entry);
        if (activity)
        {
            _activity.Add(ActivityEvent.Create(Run.ProjectId, kind, now, new ActivityDetails(ActivityActor.SoftwareEngineer,
                ReferenceType: "EngineeringRun", ReferenceId: Run.Id, ReferenceSequence: entry.Sequence, Model: Run.Model)));
        }
    }

    private static ActivityActor ActivityActorOf(Agents.AgentRole role) => Enum.Parse<ActivityActor>(role.ToString());
}
