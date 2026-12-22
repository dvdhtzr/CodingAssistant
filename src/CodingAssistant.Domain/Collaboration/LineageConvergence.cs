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

        var history = new LineageReplay(scope, approvedSha256, initialConcerns);
        foreach (var cycle in cycles)
        {
            history.Apply(cycle);
        }

        return history.Decide();
    }
}
