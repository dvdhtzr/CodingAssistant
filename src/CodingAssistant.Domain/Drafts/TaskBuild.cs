using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Drafts;

public enum TaskBuildStatus
{
    Prepared,
    ScopeAcknowledged,
    Cancelled,
}

/// <summary>Durable scope acknowledgement only; the legacy task pilot cannot execute.</summary>
public sealed class TaskBuild
{
    public const string Blocker = "INTEGRATED_SECURITY_QUALIFICATION_PENDING";

    private static readonly StateMachine<TaskBuildStatus> Transitions = new(
    [
        (TaskBuildStatus.Prepared, TaskBuildStatus.ScopeAcknowledged),
        (TaskBuildStatus.Prepared, TaskBuildStatus.Cancelled),
        (TaskBuildStatus.ScopeAcknowledged, TaskBuildStatus.Cancelled),
    ]);

    private TaskBuild()
    {
        Id = RequestId = ContractSha256 = ContractJson = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public string RequestId { get; private set; }

    public string ContractSha256 { get; private set; }

    public string ContractJson { get; private set; }

    public TaskBuildStatus Status { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset UpdatedUtc { get; private set; }

    public JsonElement ReadContract()
    {
        using var document = JsonDocument.Parse(ContractJson);
        return document.RootElement.Clone();
    }

    public static TaskBuild Prepare(ProjectId projectId, string? requestId, TaskAgentContractPreview preview, DateTimeOffset now)
    {
        var key = HexId.Require(requestId);
        TaskAgentContract.RequireProfile(preview, projectId);
        return new()
        {
            Id = HexId.New(),
            ProjectId = projectId,
            RequestId = key,
            ContractSha256 = preview.ContractSha256,
            ContractJson = preview.Contract.GetRawText(),
            Status = TaskBuildStatus.Prepared,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
    }

    public bool Matches(ProjectId projectId, TaskAgentContractPreview preview) =>
        ProjectId == projectId && !preview.ExecutionEnabled && ContractSha256 == preview.ContractSha256 &&
        ContractJson == preview.Contract.GetRawText();

    public void RequireCurrent(TaskAgentContractPreview current)
    {
        if (!Matches(ProjectId, current))
        {
            throw new DomainException(ErrorCode.SpecificationConflict);
        }
    }

    public bool Acknowledge(string? approval, DateTimeOffset now)
    {
        if (approval != "APPROVE " + ContractSha256)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        if (Status == TaskBuildStatus.ScopeAcknowledged)
        {
            return false;
        }

        Status = Transitions.Move(Status, TaskBuildStatus.ScopeAcknowledged);
        UpdatedUtc = now;
        return true;
    }

    public bool Cancel(DateTimeOffset now)
    {
        if (Status == TaskBuildStatus.Cancelled)
        {
            return false;
        }

        Status = Transitions.Move(Status, TaskBuildStatus.Cancelled);
        UpdatedUtc = now;
        return true;
    }

    public void RequireAcknowledged()
    {
        if (Status != TaskBuildStatus.ScopeAcknowledged)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }
    }
}

public sealed class TaskBuildEvent
{
    private TaskBuildEvent()
    {
        BuildId = Kind = "";
    }

    public string BuildId { get; private set; }

    public int Sequence { get; private set; }

    public string Kind { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public static TaskBuildEvent Create(string buildId, int sequence, string kind, DateTimeOffset now) =>
        sequence > 0 && (kind is "TaskScopePrepared" or "TaskScopeAcknowledged" or "TaskScopeCancelled")
            ? new() { BuildId = HexId.Require(buildId), Sequence = sequence, Kind = kind, CreatedUtc = now }
            : throw new DomainException(ErrorCode.InvalidState);
}
