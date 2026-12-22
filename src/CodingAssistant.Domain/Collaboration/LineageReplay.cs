using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>
/// Follows the recorded cycles of one approved lineage in order. A cycle that does not continue exactly from the one
/// before it, or that follows a cycle which already ended the lineage, is <see cref="ErrorCode.SourceChanged"/>.
/// </summary>
internal sealed class LineageReplay
{
    private const string Ready = "Ready";
    private const string Escalated = "Escalated";
    private const string Addressed = "StaticConcernsAddressed";
    private const string ConcernOutsideScope = "ConcernOutsideApprovedScope";

    private readonly LineageRepairScope _scope;
    private readonly string _approvedSha256;
    private readonly HashSet<string> _jobs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _runs;
    private readonly List<RepairProgressOutcome> _outcomes = [];
    private CollaborationBinding _current;
    private IReadOnlyList<LineageConcern> _concerns;
    private string _strategy = RepairStrategies.Primary;
    private string _state = Ready;
    private string? _reason;
    private bool _alternateUsed;
    private int _count;

    public LineageReplay(LineageRepairScope scope, string approvedSha256, IReadOnlyList<LineageConcern> concerns)
    {
        _scope = scope;
        _approvedSha256 = approvedSha256;
        _current = scope.Root.Source;
        _runs = new([_current.RunId], StringComparer.Ordinal);
        _concerns = Validate(concerns);
    }

    public void Apply(LineageCycleEvidence cycle)
    {
        _count++;
        RequireNext(cycle);
        _alternateUsed |= cycle.Strategy == RepairStrategies.Alternate;
        if (cycle.State != JobState.Succeeded)
        {
            Stop(cycle.State, "RepairInFlight", RepairEscalationReason.RepairCycleUnsuccessful);
            RequireNoRecheck(cycle);
            return;
        }

        AdvanceTo(cycle.Child ?? throw new DomainException(ErrorCode.SourceChanged), cycle.Binding.ChildRunId);
        if (ReadRecheck(cycle) is { } remaining)
        {
            Progress(remaining);
        }
    }

    public LineageConvergenceDecision Decide()
    {
        if (_state == Ready && _concerns.Count == 0)
        {
            _state = Addressed;
        }
        else if (_state == Ready && OutsideScope())
        {
            Escalate(ConcernOutsideScope);
        }

        return new(_state, _state == Ready ? _strategy : null, _count, _scope.MaxAdmissions - _count, _current, _concerns, _reason);
    }

    private void RequireNext(LineageCycleEvidence cycle)
    {
        var binding = cycle.Binding;
        if (_state != Ready || _concerns.Count == 0 || OutsideScope() ||
            cycle.Admission != _count || cycle.AuthoritySha256 != _approvedSha256 ||
            !HexId.IsValid(cycle.JobId) || !_jobs.Add(cycle.JobId) || !_runs.Add(binding.ChildRunId) ||
            !HexId.IsValid(binding.ChildRunId) || binding.Digest() != cycle.BindingSha256 ||
            cycle.Strategy != _strategy || binding.ProjectId != _current.ProjectId.Value ||
            binding.ParentRunId != _current.RunId || binding.ParentSourceSha256 != _current.SourceSha256 ||
            binding.ParentLineageSha256 != _current.LineageSha256 || binding.PlanSha256 != _current.PlanSha256 ||
            binding.AuthorizedPaths.Length is < 1 or > DelegatedRepairGrantBinding.MaxFiles ||
            binding.AuthorizedPaths.Distinct(StringComparer.Ordinal).Count() != binding.AuthorizedPaths.Length ||
            binding.AuthorizedPaths.Any(path => !_scope.Root.AllowedPaths.Contains(path, StringComparer.Ordinal) ||
                !_concerns.Any(c => c.Path == path)))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    private void AdvanceTo(CollaborationBinding child, string childRunId)
    {
        if (child.ProjectId != _current.ProjectId || child.RunId != childRunId ||
            child.PlanSha256 != _current.PlanSha256 || child.PolicyRevision != _current.PolicyRevision ||
            child.PolicySha256 != _current.PolicySha256 || !Sha256Hex.IsValid(child.SourceSha256) ||
            !Sha256Hex.IsValid(child.LineageSha256) || child.LineageSha256 == _current.LineageSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        _current = child;
    }

    /// <summary>Returns the concerns left by a finished recheck, or null when the recheck is missing, running or stopped.</summary>
    private IReadOnlyList<LineageConcern>? ReadRecheck(LineageCycleEvidence cycle)
    {
        var hasVerdict = cycle.RecheckVerdictsSha256 is not null || cycle.RemainingConcerns is not null;
        if (cycle.RecheckState is not { } state)
        {
            if (cycle.RecheckJobId is not null || cycle.RecheckBindingSha256 is not null || hasVerdict)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            _state = "AwaitingIndependentRecheck";
            return null;
        }

        if (!HexId.IsValid(cycle.RecheckJobId) || !_jobs.Add(cycle.RecheckJobId!) ||
            !Sha256Hex.IsValid(cycle.RecheckBindingSha256))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (state != JobState.Succeeded)
        {
            Stop(state, "RecheckInFlight", RepairEscalationReason.RepairRecheckUnsuccessful);
            return hasVerdict ? throw new DomainException(ErrorCode.SourceChanged) : null;
        }

        return Sha256Hex.IsValid(cycle.RecheckVerdictsSha256) && cycle.RemainingConcerns is { } remaining
            ? Validate(remaining)
            : throw new DomainException(ErrorCode.SourceChanged);
    }

    private void Progress(IReadOnlyList<LineageConcern> remaining)
    {
        _outcomes.Add(RepairProgress.Evaluate(ProgressInput(_concerns), ProgressInput(remaining)));
        _concerns = remaining;
        if (_concerns.Count == 0)
        {
            _state = Addressed;
            return;
        }

        var decision = RepairRecovery.Decide(_outcomes, _alternateUsed);
        if (OutsideScope())
        {
            Escalate(ConcernOutsideScope);
        }
        else if (_count >= _scope.MaxAdmissions)
        {
            Escalate(nameof(RepairEscalationReason.BudgetExhausted));
        }
        else if (decision.Action == RepairRecoveryAction.Escalate)
        {
            Escalate(decision.Reason.ToString());
        }
        else if (decision.Action == RepairRecoveryAction.ChangeStrategy)
        {
            _strategy = RepairStrategies.Alternate;
        }
    }

    /// <summary>Records a job that has not succeeded: still in flight, or stopped and escalated.</summary>
    private void Stop(JobState job, string inFlight, RepairEscalationReason stopped)
    {
        switch (job)
        {
            case JobState.Cancelled or JobState.Interrupted or JobState.Failed:
                Escalate(stopped.ToString());
                break;
            case JobState.Queued or JobState.Admitted or JobState.Running:
                _state = inFlight;
                break;
            default:
                throw new DomainException(ErrorCode.InvalidState);
        }
    }

    private void Escalate(string? reason)
    {
        _state = Escalated;
        _reason = reason;
    }

    private bool OutsideScope() => _concerns.Any(c => !_scope.Root.AllowedPaths.Contains(c.Path, StringComparer.Ordinal));

    private static IReadOnlyList<LineageConcern> Validate(IReadOnlyList<LineageConcern> concerns)
    {
        if (concerns.Count > EngineeringLimits.MaxDistinctFiles * 12 ||
            concerns.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count() != concerns.Count ||
            concerns.Any(c => !Sha256Hex.IsValid(c.Id) || !SourceRules.IsSafePath(c.Path)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return concerns.OrderBy(c => c.Id, StringComparer.Ordinal).ToArray();
    }

    private static IReadOnlyList<RepairCycleFinding> ProgressInput(IReadOnlyList<LineageConcern> concerns) =>
        concerns.Select(c => new RepairCycleFinding(c.Id, Grounded: true, Blocking: true)).ToArray();

    private static void RequireNoRecheck(LineageCycleEvidence cycle)
    {
        if (cycle.Child is not null || cycle.RecheckJobId is not null || cycle.RecheckBindingSha256 is not null ||
            cycle.RecheckVerdictsSha256 is not null || cycle.RecheckState is not null || cycle.RemainingConcerns is not null)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }
}
