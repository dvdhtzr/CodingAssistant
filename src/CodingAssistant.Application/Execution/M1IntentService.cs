using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

/// <summary>Disabled-by-default host preview boundary. No external process or runtime is registered.</summary>
internal sealed class DisabledM1PreviewSource : IM1PreviewSource
{
    public Task<M1HostPreview> ReadAsync(M1RunView run, CancellationToken cancellation) =>
        throw new DomainException(ErrorCode.ExecutionUnavailable);
}

public sealed class M1IntentService(IM1IntentStore store, IM1PreviewSource previews, TimeProvider clock)
{
    public Task<M1ControlPlanView> DraftAsync(ProjectId projectId, M1DraftPlanRequest request, CancellationToken cancellation) =>
        store.DraftAsync(projectId, request, clock.GetUtcNow(), cancellation);

    public Task<M1ControlPlanView> ApproveAsync(ProjectId projectId, M1ApprovePlanRequest request, CancellationToken cancellation) =>
        store.ApproveAsync(projectId, request, clock.GetUtcNow(), cancellation);

    public Task<M1RunView> CreateAsync(ProjectId projectId, M1CreateIntentRequest request, CancellationToken cancellation) =>
        store.CreateAsync(projectId, request, clock.GetUtcNow(), cancellation);

    public Task<IReadOnlyList<M1RunView>> ListAsync(ProjectId projectId, int limit, CancellationToken cancellation)
    {
        if (limit is < 1 or > 100)
        {
            throw new DomainException(ErrorCode.InvalidLimit);
        }

        return store.ListAsync(projectId, limit, cancellation);
    }

    public Task<M1RunView> GetAsync(string id, CancellationToken cancellation) =>
        store.GetAsync(HexId.Require(id), cancellation);

    public Task<M1ExecutionView> GetExecutionAsync(string id, CancellationToken cancellation) =>
        store.GetExecutionAsync(HexId.Require(id), cancellation);

    public async Task<M1ExecutionView> PrepareAsync(string id, CancellationToken cancellation)
    {
        var run = await GetAsync(id, cancellation);
        if (!run.PlanCurrent)
        {
            throw new DomainException(ErrorCode.PlanNotApproved);
        }

        var preview = await previews.ReadAsync(run, cancellation);
        return await store.PrepareAsync(run.Id, preview, clock.GetUtcNow(), cancellation);
    }

    public Task<M1ExecutionView> AuthorizeAsync(string id, M1AuthorizeRequest request, CancellationToken cancellation) =>
        store.AuthorizeAsync(HexId.Require(id), request.Approval, clock.GetUtcNow(), cancellation);

    public Task<M1RunView> CancelAsync(string id, bool executionOnly, CancellationToken cancellation) =>
        store.CancelAsync(HexId.Require(id), executionOnly, clock.GetUtcNow(), cancellation);

    public Task<M1RunEventPage> ReadEventsAsync(string id, long after, int limit, CancellationToken cancellation)
    {
        if (after < 0 || limit is < 1 or > 100)
        {
            throw new DomainException(ErrorCode.InvalidCursor);
        }

        return store.ReadEventsAsync(HexId.Require(id), after, limit, cancellation);
    }

    public Task<M1ResultView> GetResultAsync(string id, CancellationToken cancellation) =>
        store.GetResultAsync(HexId.Require(id), cancellation);

    public Task RecoverAsync(string id, CancellationToken cancellation) =>
        store.RecoverClosedAsync(HexId.Require(id), cancellation);

    public Task RecoverInterruptedAsync(CancellationToken cancellation) =>
        store.RecoverInterruptedAsync(clock.GetUtcNow(), cancellation);

    public async Task StartAsync(string id, CancellationToken cancellation)
    {
        await store.StartClosedAsync(HexId.Require(id), cancellation);
        throw new DomainException(ErrorCode.ExecutionUnavailable);
    }
}
