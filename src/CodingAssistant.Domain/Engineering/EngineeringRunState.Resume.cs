using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

/// <summary>Part of <see cref="EngineeringRunState"/>: resuming from a stopped run's saved source.</summary>
public sealed partial class EngineeringRunState
{
    /// <summary>
    /// Creates a new run from the latest failed or interrupted run of the same approved plan (v1 <c>Resume</c>).
    /// Only the contiguous completed prefix of tasks and its exact saved files are carried; the source run is
    /// unchanged and an inheritance receipt records the parent and its source fingerprint.
    /// </summary>
    public static EngineeringRunState Resume(EngineeringRunState previous, string? latestRunId, string model, DateTimeOffset now)
    {
        var source = previous.Run;
        // A repair child is never resumed as ordinary generation: its repair authority is one exact admission.
        if (source.Status is not (EngineeringRunStatus.Failed or EngineeringRunStatus.Interrupted) ||
            IsStoppedRepairPhase(source.Phase) || source.Phase == RepairSourceGeneratedPhase)
        {
            throw new DomainException(ErrorCode.ResumeNotAvailable);
        }

        previous.RequireBinding();
        if (latestRunId != source.Id)
        {
            throw new DomainException(ErrorCode.StaleSourceRun);
        }

        var outline = previous.Planning.LatestPlan!.Outline.Tasks;
        var carried = CarriedTasks(previous.Tasks, outline);
        var files = previous._files;
        if (files.Any(f => !carried.Any(t => t.WorkItemId == f.WorkItemId) || !SourceRules.IsSafePath(f.Path) ||
            Sha256Hex.Of(f.Content).Value != f.Sha256))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (files.Count is 0 or > EngineeringLimits.MaxDistinctFiles ||
            files.Sum(f => (long)f.Content.Length) > EngineeringLimits.MaxTotalCharacters)
        {
            throw new DomainException(ErrorCode.ResumeNotAvailable);
        }

        var run = EngineeringRun.Create(source.ProjectId, source.PlanRevision, source.PlanSha256, source.SpecificationVersion,
            source.SpecificationSha256, source.ArchitectureSha256, Inference.ModelName.Require(model), now, "Resumed");
        var state = new EngineeringRunState(previous.Planning, run, [], [], []);
        state._added.Add(run);
        foreach (var (item, ordinal) in outline.Select((t, i) => (t, i)))
        {
            var task = carried.SingleOrDefault(t => t.WorkItemId == item.Id) is { } prior
                ? EngineeringRunTask.Carried(run.Id, prior)
                : EngineeringRunTask.Pending(run.Id, item.Id, ordinal, item.Title);
            state._tasks.Add(task);
            state._added.Add(task);
        }

        foreach (var file in files)
        {
            var copy = file.CopyTo(run.Id);
            state._files.Add(copy);
            state._added.Add(copy);
        }

        state._added.Add(EngineeringSourceInheritance.Record(run.Id, source.Id, previous.SourceFingerprint(), SourceInheritanceKind.Resume));
        state.Record("EngineeringRunResumed", $"Carried forward {carried.Count} approved task(s), {files.Count} saved file(s) " +
            $"from run {source.Id}; remaining assignments unverified", now);
        return state;
    }

    private static List<EngineeringRunTask> CarriedTasks(IReadOnlyList<EngineeringRunTask> tasks,
        IReadOnlyList<ImplementationWorkItem> outline)
    {
        var carried = new List<EngineeringRunTask>();
        var sawIncomplete = false;
        foreach (var (task, ordinal) in tasks.Select((t, i) => (t, i)))
        {
            if (ordinal >= outline.Count || task.Ordinal != ordinal || task.WorkItemId != outline[ordinal].Id ||
                task.Title != outline[ordinal].Title)
            {
                throw new DomainException(ErrorCode.StaleImplementationPlan);
            }

            switch (task.Status)
            {
                case EngineeringTaskStatus.Completed when !sawIncomplete && task.Summary is not null && task.CompletedUtc is not null:
                    carried.Add(task);
                    break;
                case EngineeringTaskStatus.Failed or EngineeringTaskStatus.Interrupted or EngineeringTaskStatus.Pending:
                    sawIncomplete = true;
                    break;
                default:
                    throw new DomainException(ErrorCode.ResumeNotAvailable);
            }
        }

        return tasks.Count == outline.Count && sawIncomplete && carried.Count > 0
            ? carried
            : throw new DomainException(ErrorCode.ResumeNotAvailable);
    }
}
