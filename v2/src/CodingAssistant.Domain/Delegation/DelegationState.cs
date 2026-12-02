using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Delegation;

/// <summary>
/// A project's delegation policy revisions, checked against its planning state (v1
/// <c>EngineeringDelegationStore</c>). Proposals bind the current approved plan; approval and revocation
/// name the exact revision and hash. The store loads this with the planning state in one transaction.
/// </summary>
public sealed class DelegationState
{
    private readonly List<DelegationPolicy> _policies;
    private readonly List<object> _added = [];

    public DelegationState(PlanningState planning, IEnumerable<DelegationPolicy> policies)
    {
        Planning = planning;
        _policies = [.. policies.OrderBy(p => p.Revision)];
    }

    public PlanningState Planning { get; }

    public ProjectId ProjectId => Planning.ProjectId;

    public IReadOnlyList<DelegationPolicy> History => _policies;

    public DelegationPolicy? Latest => _policies.LastOrDefault();

    /// <summary>New entities created by the last change, for the store to insert.</summary>
    public IReadOnlyList<object> Added => _added;

    /// <summary>The approved plan still in force, or null.</summary>
    public ImplementationPlan? CurrentPlan
    {
        get
        {
            try
            {
                return Planning.RequireCurrentApprovedPlan();
            }
            catch (DomainException)
            {
                return null;
            }
        }
    }

    /// <summary>Only the latest revision can be current, and only while it is bound to the plan in force.</summary>
    public bool IsCurrent(DelegationPolicy policy) =>
        ReferenceEquals(policy, Latest) && CurrentPlan is { } plan && policy.IsBoundTo(plan);

    /// <summary>The status to show: a proposed or approved policy for an outdated plan reads STALE_APPROVALS.</summary>
    public string EffectiveStatus(DelegationPolicy policy) =>
        !IsCurrent(policy) && policy.Status is DelegationStatus.Approved or DelegationStatus.Proposed
            ? "STALE_APPROVALS"
            : policy.Status.ToString();

    public DelegationPolicy Propose(int expectedRevision, string? planSha256, IReadOnlyList<string>? operations, DateTimeOffset now)
    {
        if (expectedRevision < 0 || operations is null || operations.Count is < 1 or > 6 ||
            operations.Distinct(StringComparer.Ordinal).Count() != operations.Count ||
            operations.Any(op => !Enum.GetNames<DelegatedOperation>().Contains(op, StringComparer.Ordinal)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var plan = Planning.RequireCurrentApprovedPlan();
        if (planSha256 != plan.PlanSha256)
        {
            throw new DomainException(ErrorCode.StaleImplementationPlan);
        }

        if ((Latest?.Revision ?? 0) != expectedRevision)
        {
            throw new DomainException(ErrorCode.StaleDelegationPolicy);
        }

        if (Latest is { Status: DelegationStatus.Approved or DelegationStatus.Proposed } previous)
        {
            previous.Supersede();
        }

        var policy = DelegationPolicy.Propose(ProjectId, expectedRevision + 1, plan,
            [.. operations.Order(StringComparer.Ordinal)], now);
        _policies.Add(policy);
        _added.Add(policy);
        return policy;
    }

    public DelegationPolicy Approve(int revision, string? policySha256, string? confirmation, DateTimeOffset now)
    {
        var policy = Exact(DelegationStatus.Proposed, revision, policySha256, confirmation, "APPROVE ");
        var plan = Planning.RequireCurrentApprovedPlan();
        if (!policy.IsBoundTo(plan))
        {
            throw new DomainException(ErrorCode.StaleDelegationPolicy);
        }

        policy.Approve(now);
        return policy;
    }

    /// <summary>Revokes the latest proposed or approved policy. Revocation never needs a current plan.</summary>
    public DelegationPolicy Revoke(int revision, string? policySha256, string? confirmation)
    {
        var policy = Exact(Latest?.Status is DelegationStatus.Approved ? DelegationStatus.Approved : DelegationStatus.Proposed,
            revision, policySha256, confirmation, "REVOKE ");
        policy.Revoke();
        return policy;
    }

    /// <summary>
    /// Checks that <paramref name="role"/> may perform <paramref name="operation"/> under the exact approved
    /// policy revision, still bound to the plan in force (v1 <c>Require</c>). Callers must also pass the
    /// action's own admission checks; this never grants anything by itself.
    /// </summary>
    public void Authorize(AgentRole role, DelegatedOperation operation, int revision, string? policySha256)
    {
        AgentCapabilities.Require(role, DelegationPolicy.CapabilityFor(operation));
        if (Latest is not { Status: DelegationStatus.Approved } policy || policy.Revision != revision ||
            policy.PolicySha256 != policySha256 || !policy.Operations.Contains(operation))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (!policy.IsBoundTo(Planning.RequireCurrentApprovedPlan()))
        {
            throw new DomainException(ErrorCode.StaleDelegationPolicy);
        }
    }

    private DelegationPolicy Exact(DelegationStatus expected, int revision, string? policySha256, string? confirmation,
        string phrase)
    {
        var policy = Latest ?? throw new DomainException(ErrorCode.NotFound);
        return policy.Status == expected && policy.Revision == revision && policy.PolicySha256 == policySha256 &&
            confirmation == phrase + policy.PolicySha256
            ? policy
            : throw new DomainException(ErrorCode.ApprovalMismatch);
    }
}
