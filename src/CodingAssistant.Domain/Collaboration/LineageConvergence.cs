using System.Text.Json.Serialization;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>Separate explicit owner authority for a bounded linear repair lineage, not an extension of a one-use grant.
/// No existing authorization can silently acquire this budget. The persistence layer must prove owner approval,
/// accepted receipts, and the exact current child before admitting or committing work.</summary>
public sealed record LineageRepairScope(DelegatedRepairGrantBinding Root, int MaxAdmissions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool AllowInScopeAdditionalConcerns = false)
{
    public static LineageRepairScope Preview(string id, CollaborationSession session, CollaborationBinding current,
        DelegationState delegation, EngineeringRunState source, IReadOnlyList<string> paths, int maxAdmissions, bool allowInScopeAdditionalConcerns = false)
    {
        if (maxAdmissions is < 1 or > RepairRecovery.Budget)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new(DelegatedRepairGrantBinding.Preview(id, session, current, delegation, source, paths), maxAdmissions, allowInScopeAdditionalConcerns);
    }

    public string Digest() => CanonicalJson.Hash(this).Value;

    public void RequireApproval(string? hash, string? confirmation)
    {
        if (MaxAdmissions is < 1 or > RepairRecovery.Budget || hash != Digest() ||
            confirmation != "AUTHORIZE LINEAGE REPAIR " + hash)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }
    }
}

/// <summary>A stable grounded blocking concern from host-reconstructed review/recheck evidence.</summary>
public sealed record LineageConcern(string Id, string Path);

/// <summary>Trusted store projection only. A failed, cancelled or interrupted job still consumes one admission.
/// A completed recheck must bind the exact child source and lineage, not just the child run ID.</summary>
public sealed record LineageCycleEvidence(int Admission, string JobId, string AuthoritySha256, RepairCycleBinding Binding,
    string BindingSha256, string Strategy, JobState State, CollaborationBinding? Child,
    string? RecheckJobId, string? RecheckBindingSha256, string? RecheckVerdictsSha256,
    JobState? RecheckState, IReadOnlyList<LineageConcern>? RemainingConcerns);

public sealed record LineageConvergenceDecision(string State, string? NextStrategy, int ConsumedAdmissions,
    int RemainingAdmissions, CollaborationBinding Current, IReadOnlyList<LineageConcern> OpenConcerns,
    string? Reason)
{
    public bool SourceWriteAuthorized => false;
    public bool Verified => false;
    public bool ExecutionEnabled => false;
}

/// <summary>Deterministic continuation contract. It never admits work and never treats disappearance of static
/// concerns as runtime verification. Every input must be reconstructed by the durable store, not supplied by HTTP
/// or a model. The store must additionally enforce one unrevoked authorization, epoch and atomic consumption.</summary>
public static class LineageConvergence
{
    public static LineageConvergenceDecision Evaluate(LineageRepairScope scope, string approvedSha256,
        IReadOnlyList<LineageConcern> initialConcerns, IReadOnlyList<LineageCycleEvidence> cycles)
    {
        scope.RequireApproval(approvedSha256, "AUTHORIZE LINEAGE REPAIR " + approvedSha256);
        if (cycles.Count > scope.MaxAdmissions || scope.Root.AllowedPaths.Count is < 1 or > DelegatedRepairGrantBinding.MaxFiles ||
            scope.Root.AllowedPaths.Distinct(StringComparer.Ordinal).Count() != scope.Root.AllowedPaths.Count ||
            scope.Root.AllowedPaths.Any(path => !SourceRules.IsSafePath(path)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var current = scope.Root.Source;
        var concerns = ValidateConcerns(initialConcerns);
        var jobs = new HashSet<string>(StringComparer.Ordinal);
        var runs = new HashSet<string>([current.RunId], StringComparer.Ordinal);
        var outcomes = new List<RepairProgressOutcome>();
        var alternateUsed = false;
        var strategy = RepairStrategies.Primary;
        var state = "Ready";
        string? reason = null;

        for (var i = 0; i < cycles.Count; i++)
        {
            var cycle = cycles[i];
            if (state != "Ready" || concerns.Count == 0 || OutsideScope(scope, concerns) ||
                cycle.Admission != i + 1 || cycle.AuthoritySha256 != approvedSha256 ||
                !HexId.IsValid(cycle.JobId) || !jobs.Add(cycle.JobId) || !runs.Add(cycle.Binding.ChildRunId) ||
                !HexId.IsValid(cycle.Binding.ChildRunId) || cycle.Binding.Digest() != cycle.BindingSha256 ||
                cycle.Strategy != strategy || cycle.Binding.ProjectId != current.ProjectId.Value ||
                cycle.Binding.ParentRunId != current.RunId || cycle.Binding.ParentSourceSha256 != current.SourceSha256 ||
                cycle.Binding.ParentLineageSha256 != current.LineageSha256 || cycle.Binding.PlanSha256 != current.PlanSha256 ||
                cycle.Binding.AuthorizedPaths.Length is < 1 or > DelegatedRepairGrantBinding.MaxFiles ||
                cycle.Binding.AuthorizedPaths.Distinct(StringComparer.Ordinal).Count() != cycle.Binding.AuthorizedPaths.Length ||
                cycle.Binding.AuthorizedPaths.Any(path => !scope.Root.AllowedPaths.Contains(path, StringComparer.Ordinal) ||
                    !concerns.Any(c => c.Path == path)))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            alternateUsed |= cycle.Strategy == RepairStrategies.Alternate;
            if (cycle.State is JobState.Cancelled or JobState.Interrupted or JobState.Failed)
            {
                state = "Escalated";
                reason = nameof(RepairEscalationReason.RepairCycleUnsuccessful);
                RequireNoRecheck(cycle);
                continue;
            }

            if (cycle.State != JobState.Succeeded)
            {
                if (cycle.State is not (JobState.Queued or JobState.Admitted or JobState.Running))
                {
                    throw new DomainException(ErrorCode.InvalidState);
                }

                state = "RepairInFlight";
                RequireNoRecheck(cycle);
                continue;
            }

            var child = cycle.Child ?? throw new DomainException(ErrorCode.SourceChanged);
            if (child.ProjectId != current.ProjectId || child.RunId != cycle.Binding.ChildRunId ||
                child.PlanSha256 != current.PlanSha256 || child.PolicyRevision != current.PolicyRevision ||
                child.PolicySha256 != current.PolicySha256 || !Sha256Hex.IsValid(child.SourceSha256) ||
                !Sha256Hex.IsValid(child.LineageSha256) || child.LineageSha256 == current.LineageSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            current = child;
            if (cycle.RecheckState is null)
            {
                if (cycle.RecheckJobId is not null || cycle.RecheckBindingSha256 is not null ||
                    cycle.RecheckVerdictsSha256 is not null || cycle.RemainingConcerns is not null)
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                state = "AwaitingIndependentRecheck";
                continue;
            }

            if (!HexId.IsValid(cycle.RecheckJobId) || !jobs.Add(cycle.RecheckJobId!) ||
                !Sha256Hex.IsValid(cycle.RecheckBindingSha256))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            if (cycle.RecheckState is JobState.Cancelled or JobState.Interrupted or JobState.Failed)
            {
                state = "Escalated";
                reason = nameof(RepairEscalationReason.RepairRecheckUnsuccessful);
            }
            else if (cycle.RecheckState != JobState.Succeeded)
            {
                if (cycle.RecheckState is not (JobState.Queued or JobState.Admitted or JobState.Running))
                {
                    throw new DomainException(ErrorCode.InvalidState);
                }

                state = "RecheckInFlight";
            }

            if (state != "Ready")
            {
                if (cycle.RecheckVerdictsSha256 is not null || cycle.RemainingConcerns is not null)
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                continue;
            }

            if (!Sha256Hex.IsValid(cycle.RecheckVerdictsSha256) || cycle.RemainingConcerns is null)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var remaining = ValidateConcerns(cycle.RemainingConcerns);
            outcomes.Add(RepairProgress.Evaluate(ProgressInput(concerns), ProgressInput(remaining)));
            concerns = remaining;
            if (concerns.Count == 0)
            {
                state = "StaticConcernsAddressed";
                continue;
            }

            var decision = RepairRecovery.Decide(outcomes, alternateUsed);
            if (OutsideScope(scope, concerns))
            {
                state = "Escalated";
                reason = "ConcernOutsideApprovedScope";
            }
            else if (i + 1 >= scope.MaxAdmissions)
            {
                state = "Escalated";
                reason = nameof(RepairEscalationReason.BudgetExhausted);
            }
            else if (decision.Action == RepairRecoveryAction.Escalate)
            {
                state = "Escalated";
                reason = decision.Reason.ToString();
            }
            else if (decision.Action == RepairRecoveryAction.ChangeStrategy)
            {
                strategy = RepairStrategies.Alternate;
            }
        }

        if (state == "Ready" && concerns.Count == 0)
        {
            state = "StaticConcernsAddressed";
        }
        else if (state == "Ready" && OutsideScope(scope, concerns))
        {
            state = "Escalated";
            reason = "ConcernOutsideApprovedScope";
        }

        return new(state, state == "Ready" ? strategy : null, cycles.Count, scope.MaxAdmissions - cycles.Count,
            current, concerns, reason);
    }

    private static bool OutsideScope(LineageRepairScope scope, IReadOnlyList<LineageConcern> concerns) =>
        concerns.Any(c => !scope.Root.AllowedPaths.Contains(c.Path, StringComparer.Ordinal));

    private static IReadOnlyList<LineageConcern> ValidateConcerns(IReadOnlyList<LineageConcern> concerns)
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
