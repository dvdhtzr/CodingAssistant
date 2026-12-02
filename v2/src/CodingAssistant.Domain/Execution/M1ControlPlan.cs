using System.Text.Json;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

public enum M1ControlPlanStatus
{
    Pending,
    Approved,
    Superseded,
}

/// <summary>The legacy M2 control plan, distinct from the Technical Lead implementation plan.
/// It describes the owner's intent to use the fixed M1 fixture; no approval of this record enables execution.</summary>
public sealed class M1ControlPlan
{
    public const string Scope = "planning-only-no-execution";

    public static readonly StateMachine<M1ControlPlanStatus> Transitions = new([
        (M1ControlPlanStatus.Pending, M1ControlPlanStatus.Approved),
        (M1ControlPlanStatus.Pending, M1ControlPlanStatus.Superseded),
        (M1ControlPlanStatus.Approved, M1ControlPlanStatus.Superseded),
    ]);

    private M1ControlPlan()
    {
        Summary = PlanHash = "";
    }

    public ProjectId ProjectId { get; private set; }

    public int Version { get; private set; }

    public string Summary { get; private set; }

    public string Model => TaskAgentContract.QualifiedModel;

    public string PlanHash { get; private set; }

    public M1ControlPlanStatus Status { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset? ApprovedUtc { get; private set; }

    public bool ExecutionEnabled => false;

    public static M1ControlPlan Draft(ProjectId projectId, int expectedVersion, M1ControlPlan? latest,
        string? summary, DateTimeOffset now)
    {
        _ = ProjectId.Parse(projectId.Value);
        var clean = summary?.Trim();
        if (string.IsNullOrEmpty(clean) || clean.Length > 1500 ||
            clean.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (expectedVersion < 0 || expectedVersion == int.MaxValue)
        {
            throw new DomainException(ErrorCode.InvalidVersion);
        }

        if ((latest?.Version ?? 0) != expectedVersion ||
            (latest is not null && (latest.ProjectId != projectId || latest.Status == M1ControlPlanStatus.Superseded)))
        {
            throw new DomainException(ErrorCode.StaleVersion);
        }

        var version = expectedVersion + 1;
        // v1 external control-plan digest is over PascalCase JSON in the original property order.
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Schema = "codingassistant-control-plan-v1",
            TaskId = projectId.Value,
            Version = version,
            Summary = clean,
            Model = TaskAgentContract.QualifiedModel,
            Scope,
            ExecutionEnabled = false,
        });
        var plan = new M1ControlPlan
        {
            ProjectId = projectId,
            Version = version,
            Summary = clean,
            PlanHash = Sha256Hex.Of(bytes).Value,
            Status = M1ControlPlanStatus.Pending,
            CreatedUtc = now,
        };
        if (latest is not null)
        {
            latest.Status = Transitions.Move(latest.Status, M1ControlPlanStatus.Superseded);
        }

        return plan;
    }

    public bool Approve(int version, string? approval, DateTimeOffset now)
    {
        if (version < 1)
        {
            throw new DomainException(ErrorCode.InvalidVersion);
        }

        if (version != Version || Status == M1ControlPlanStatus.Superseded)
        {
            throw new DomainException(ErrorCode.StaleVersion);
        }

        if (approval != "APPROVE " + PlanHash)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        if (Status == M1ControlPlanStatus.Approved)
        {
            return false;
        }

        Status = Transitions.Move(Status, M1ControlPlanStatus.Approved);
        ApprovedUtc = now;
        return true;
    }
}
