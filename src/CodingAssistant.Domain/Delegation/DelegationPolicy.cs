using System.Text.Json;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Delegation;

/// <summary>
/// The routine actions an owner may delegate (v1 <c>EngineeringDelegationStore.AllowedOperations</c>).
/// There is deliberately no execution, Git, deployment, scope-expansion or approval operation.
/// </summary>
public enum DelegatedOperation
{
    SendMessage,
    ScheduleWork,
    WriteSource,
    ReviewCode,
    ReviewAcceptance,
    RequestRepair,
}

public enum DelegationStatus
{
    Proposed,
    Approved,
    Superseded,
    Revoked,
}

/// <summary>
/// One revision of the owner's opt-in for future autonomous routine actions, bound to the exact
/// approved plan. It is an additional gate, never an alternative to an action's own admission checks.
/// </summary>
public sealed class DelegationPolicy
{
    public const int SchemaVersion = 1;

    public static readonly StateMachine<DelegationStatus> Transitions = new([
        (DelegationStatus.Proposed, DelegationStatus.Approved),
        (DelegationStatus.Proposed, DelegationStatus.Superseded),
        (DelegationStatus.Proposed, DelegationStatus.Revoked),
        (DelegationStatus.Approved, DelegationStatus.Superseded),
        (DelegationStatus.Approved, DelegationStatus.Revoked),
    ]);

    // For EF Core materialization only.
    private DelegationPolicy()
    {
        PlanSha256 = SpecificationSha256 = ArchitectureSha256 = OperationsJson = PolicySha256 = "";
    }

    public ProjectId ProjectId { get; private set; }

    public int Revision { get; private set; }

    public int PlanRevision { get; private set; }

    public string PlanSha256 { get; private set; }

    public int SpecificationVersion { get; private set; }

    public string SpecificationSha256 { get; private set; }

    public string ArchitectureSha256 { get; private set; }

    /// <summary>Operation names, sorted ordinally.</summary>
    public string OperationsJson { get; private set; }

    public string PolicySha256 { get; private set; }

    public DelegationStatus Status { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset? ApprovedUtc { get; private set; }

    public IReadOnlyList<DelegatedOperation> Operations =>
        [.. (JsonSerializer.Deserialize<string[]>(OperationsJson) ?? []).Select(Enum.Parse<DelegatedOperation>)];

    /// <summary>Whether the policy was made for exactly this plan and its approvals.</summary>
    public bool IsBoundTo(ImplementationPlan plan) =>
        PlanRevision == plan.Revision && PlanSha256 == plan.PlanSha256 &&
        SpecificationVersion == plan.SpecificationVersion && SpecificationSha256 == plan.SpecificationSha256 &&
        ArchitectureSha256 == plan.ArchitectureSha256;

    /// <summary>The capability a role needs to act on <paramref name="operation"/> (v1 <c>Require</c>).</summary>
    public static AgentCapability CapabilityFor(DelegatedOperation operation) => operation switch
    {
        DelegatedOperation.SendMessage => AgentCapability.SendMessage,
        DelegatedOperation.ScheduleWork or DelegatedOperation.RequestRepair => AgentCapability.ScheduleWork,
        DelegatedOperation.WriteSource => AgentCapability.WriteSource,
        DelegatedOperation.ReviewCode => AgentCapability.ReviewCode,
        DelegatedOperation.ReviewAcceptance => AgentCapability.ReviewAcceptance,
        _ => throw new DomainException(ErrorCode.AgentCapabilityDenied),
    };

    internal static DelegationPolicy Propose(ProjectId projectId, int revision, ImplementationPlan plan,
        IReadOnlyList<string> operations, DateTimeOffset now)
    {
        var hash = BindingDigest(projectId, revision, plan.Revision, plan.PlanSha256,
            plan.SpecificationVersion, plan.SpecificationSha256, plan.ArchitectureSha256, operations);
        return new DelegationPolicy
        {
            ProjectId = projectId,
            Revision = revision,
            PlanRevision = plan.Revision,
            PlanSha256 = plan.PlanSha256,
            SpecificationVersion = plan.SpecificationVersion,
            SpecificationSha256 = plan.SpecificationSha256,
            ArchitectureSha256 = plan.ArchitectureSha256,
            OperationsJson = JsonSerializer.Serialize(operations),
            PolicySha256 = hash,
            Status = DelegationStatus.Proposed,
            CreatedUtc = now,
        };
    }

    /// <summary>Reconstructs the original approval digest from persisted immutable fields.</summary>
    public bool HasValidBinding()
    {
        try
        {
            var operations = JsonSerializer.Deserialize<string[]>(OperationsJson);
            return operations is { Length: >= 1 and <= 6 } &&
                operations.All(op => Enum.GetNames<DelegatedOperation>().Contains(op, StringComparer.Ordinal)) &&
                operations.SequenceEqual(operations.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)) &&
                PolicySha256 == BindingDigest(ProjectId, Revision, PlanRevision, PlanSha256, SpecificationVersion,
                    SpecificationSha256, ArchitectureSha256, operations);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string BindingDigest(ProjectId project, int revision, int planRevision, string planSha256,
        int specificationVersion, string specificationSha256, string architectureSha256, IReadOnlyList<string> operations) =>
        CanonicalJson.Hash(new
        {
            schemaVersion = SchemaVersion,
            projectId = project.Value,
            revision,
            planRevision,
            planSha256,
            specificationVersion,
            specificationSha256,
            architectureSha256,
            operations,
        }).Value;

    internal void Approve(DateTimeOffset now)
    {
        Status = Transitions.Move(Status, DelegationStatus.Approved);
        ApprovedUtc = now;
    }

    internal void Supersede() => Status = Transitions.Move(Status, DelegationStatus.Superseded);

    internal void Revoke() => Status = Transitions.Move(Status, DelegationStatus.Revoked);
}
