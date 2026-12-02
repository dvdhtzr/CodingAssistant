using System.Text.Json;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Drafts;

public sealed record PrepareTaskBuildRequest(string? RequestId);

public sealed record AcknowledgeTaskBuildRequest(string? Approval);

public sealed record TaskBuildView(string Id, string TaskId, string ContractSha256, JsonElement Contract, string State,
    bool ExecutionEnabled, string Blocker, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc)
{
    public static TaskBuildView From(TaskBuild build) => new(build.Id, build.ProjectId.Value, build.ContractSha256,
        build.ReadContract(), build.Status.ToString(), false, TaskBuild.Blocker, build.CreatedUtc, build.UpdatedUtc);
}

public sealed record TaskBuildReceipt(int Sequence, string Kind, DateTimeOffset CreatedUtc)
{
    public static TaskBuildReceipt From(TaskBuildEvent entry) => new(entry.Sequence, entry.Kind, entry.CreatedUtc);
}

public sealed record TaskBuildSnapshot(TaskBuildView Build, IReadOnlyList<TaskBuildReceipt> Events);

public sealed record TaskBuildEventPage(IReadOnlyList<TaskBuildReceipt> Events, int NextCursor);

/// <summary>All current-contract checks and state changes share the owning store's transaction.</summary>
public interface ITaskBuildStore
{
    Task<TaskAgentContractPreview> PreviewAsync(ProjectId projectId, CancellationToken cancellation);

    Task<TaskBuildSnapshot?> LatestAsync(ProjectId projectId, CancellationToken cancellation);

    Task<TaskBuildSnapshot> GetAsync(string buildId, CancellationToken cancellation);

    Task<TaskBuildSnapshot> PrepareAsync(ProjectId projectId, string requestId, DateTimeOffset now, CancellationToken cancellation);

    Task<TaskBuildSnapshot> AcknowledgeAsync(string buildId, string? approval, DateTimeOffset now, CancellationToken cancellation);

    Task<TaskBuildSnapshot> CancelAsync(string buildId, DateTimeOffset now, CancellationToken cancellation);

    Task RequireStartGateAsync(string buildId, CancellationToken cancellation);

    Task<TaskBuildEventPage> ReadEventsAsync(string buildId, int after, int limit, CancellationToken cancellation);
}
