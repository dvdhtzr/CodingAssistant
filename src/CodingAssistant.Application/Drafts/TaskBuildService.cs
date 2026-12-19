using CodingAssistant.Domain;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Drafts;

/// <summary>Planning-only task scope use cases. There is deliberately no execution adapter dependency.</summary>
public sealed class TaskBuildService(ITaskBuildStore store, TimeProvider clock)
{
    public Task<TaskAgentContractPreview> PreviewAsync(ProjectId projectId, CancellationToken cancellation) =>
        store.PreviewAsync(projectId, cancellation);

    public Task<TaskBuildSnapshot?> LatestAsync(ProjectId projectId, CancellationToken cancellation) =>
        store.LatestAsync(projectId, cancellation);

    public Task<TaskBuildSnapshot> GetAsync(string buildId, CancellationToken cancellation) =>
        store.GetAsync(HexId.Require(buildId), cancellation);

    public Task<TaskBuildSnapshot> PrepareAsync(ProjectId projectId, PrepareTaskBuildRequest request, CancellationToken cancellation) =>
        store.PrepareAsync(projectId, HexId.Require(request.RequestId), clock.GetUtcNow(), cancellation);

    public Task<TaskBuildSnapshot> AcknowledgeAsync(string buildId, AcknowledgeTaskBuildRequest request, CancellationToken cancellation) =>
        store.AcknowledgeAsync(HexId.Require(buildId), request.Approval, clock.GetUtcNow(), cancellation);

    public Task<TaskBuildSnapshot> CancelAsync(string buildId, CancellationToken cancellation) =>
        store.CancelAsync(HexId.Require(buildId), clock.GetUtcNow(), cancellation);

    public async Task StartAsync(string buildId, CancellationToken cancellation)
    {
        await store.RequireStartGateAsync(HexId.Require(buildId), cancellation);
        // No executable fingerprint, OS qualification or exact runtime authorization exists.
        throw new DomainException(ErrorCode.ExecutionUnavailable);
    }

    public Task<TaskBuildEventPage> ReadEventsAsync(string buildId, int after, int limit, CancellationToken cancellation)
    {
        var id = HexId.Require(buildId);
        if (after < 0 || limit is < 1 or > 100)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return store.ReadEventsAsync(id, after, limit, cancellation);
    }
}
