using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

public sealed partial class EngineeringRunState
{
    public const string NativeAtlasAdmitted = "EngineerNativeAtlasAdmitted";
    public const string NativeAtlasCompleted = "EngineerNativeAtlasCompleted";

    /// <summary>Recheck current task and all approved source-only binding fields, inside the owner's transaction.</summary>
    public void RequireNativeEngineer(NativeEngineerScope scope)
    {
        scope.Validate();
        RequireRunningTask(scope.WorkItemId);
        if (Run.ProjectId != scope.ProjectId || Run.Id != scope.RunId || Run.JobId != scope.JobId ||
            Run.Model != scope.Model || Run.PlanRevision != scope.PlanRevision || Run.PlanSha256 != scope.PlanSha256 ||
            Run.SpecificationVersion != scope.SpecificationVersion || Run.SpecificationSha256 != scope.SpecificationSha256 ||
            Run.ArchitectureSha256 != scope.ArchitectureSha256 || Run.Strategy != "Primary" ||
            (Run.Phase is not ("Queued" or "Resumed") && !Run.Phase.StartsWith("Saved:", StringComparison.Ordinal)))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (SourceFingerprint() != scope.SourceSha256 || _files.Any(file => Sha256Hex.Of(file.Content).Value != file.Sha256))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    /// <summary>A candidate cannot bypass unfinished, foreign or later native calls on the current task.</summary>
    public void RequireQualifiedCandidate(QualifiedEngineerCandidate candidate)
    {
        candidate.Validate();
        var scope = candidate.Scope;
        RequireNativeEngineer(scope);
        var prefix = scope.WorkItemId + ":";
        var invocation = prefix + scope.InvocationId + ":";
        var prior = _events.Where(e => e.Kind == NativeAtlasAdmitted &&
            e.Detail.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        if ((!scope.Qualification.NativeAtlas && prior.Length != 0) ||
            prior.Any(e => !e.Detail.StartsWith(invocation, StringComparison.Ordinal) ||
                !int.TryParse(e.Detail.Split(':')[2], out var round) || round >= candidate.Round ||
                _events.Count(completed => completed.Kind == NativeAtlasCompleted && completed.Detail == e.Detail) != 1))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }
    }

    /// <summary>Burn the exact dispatch receipt before a read-only lookup. No replay of an admitted call.</summary>
    public void AdmitNativeAtlas(NativeEngineerScope scope, NativeAtlasTurn turn, DateTimeOffset now)
    {
        RequireNativeEngineer(scope);
        var detail = turn.Receipt(scope);
        var taskPrefix = scope.WorkItemId + ":";
        var invocationPrefix = taskPrefix + scope.InvocationId + ":";
        var prior = _events.Where(e => e.Kind == NativeAtlasAdmitted &&
            e.Detail.StartsWith(taskPrefix, StringComparison.Ordinal)).ToArray();
        if (!scope.Qualification.NativeAtlas || _files.Count == 0 || prior.Length >= 2 || turn.Ordinal != prior.Length + 1 ||
            prior.Any(e => !e.Detail.StartsWith(invocationPrefix, StringComparison.Ordinal) ||
                e.Detail.Contains(":" + turn.LeaseId + ":", StringComparison.Ordinal) ||
                !_events.Any(completed => completed.Kind == NativeAtlasCompleted && completed.Detail == e.Detail)))
        {
            throw new DomainException(ErrorCode.AtlasToolLimit);
        }

        // One admitted call per round, monotone within the same task and invocation.
        if (prior.Any(e => !int.TryParse(e.Detail.Split(':')[2], out var round) || round >= turn.Round))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        Record(NativeAtlasAdmitted, detail, now);
    }

    /// <summary>Read-only proof that the exact native call was admitted and completed, not permission to replay it.</summary>
    public bool HasCompletedNativeAtlas(NativeEngineerScope scope, NativeAtlasTurn turn)
    {
        RequireNativeEngineer(scope);
        var detail = turn.Receipt(scope);
        return _events.Count(e => e.Kind == NativeAtlasAdmitted && e.Detail == detail) == 1 &&
            _events.Count(e => e.Kind == NativeAtlasCompleted && e.Detail == detail) == 1;
    }

    /// <summary>Recheck the same scope, record the bounded result metadata, and close the exact admission.</summary>
    public void CompleteNativeAtlas(NativeEngineerScope scope, NativeAtlasTurn turn,
        string sourceRevision, int resultCount, DateTimeOffset now)
    {
        RequireNativeEngineer(scope);
        var detail = turn.Receipt(scope);
        if (_events.Count(e => e.Kind == NativeAtlasAdmitted && e.Detail == detail) != 1 ||
            _events.Any(e => e.Kind == NativeAtlasCompleted && e.Detail == detail))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var max = turn.Operation switch
        {
            "atlas.find_symbols" => 12,
            "atlas.get_relationships" => 16,
            _ => 1,
        };
        if (resultCount < 0 || resultCount > max)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        RecordAtlasInspection(scope.WorkItemId, turn.Operation, sourceRevision, resultCount, now);
        Record(NativeAtlasCompleted, detail, now);
    }
}
