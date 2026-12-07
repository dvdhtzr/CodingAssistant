using CodingAssistant.Application.Activity;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.Collaboration;

public sealed record StartCollaborationRequest(string? RequestId, string? RunId, string? BindingSha256, string? Confirmation);

public sealed record ChangeCollaborationRequest(int ExpectedRevision, string? BindingSha256, string? Confirmation);

public sealed record CollaborationPreview(CollaborationBinding Binding, string BindingSha256)
{
    public bool RepairAuthorized => false;
    public bool ExecutionEnabled => false;
}

public sealed record CollaborationView(string Id, int Revision, string State, CollaborationBinding Binding, string BindingSha256,
    bool Current, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc)
{
    // Only a current session can dispatch a review after an accepted structured Technical Lead decision.
    public bool DispatchEnabled => Current;
    // Session creation itself never invokes an agent.
    public bool DecisionJobsSupported => true;
    public bool IndependentReviewDispatchSupported => true;
    public bool RepairAuthorized => false;
    public bool ExecutionEnabled => false;
    public bool Verified => false;
}

public interface ICollaborationStore
{
    Task<CollaborationPreview> PreviewAsync(ProjectId project, string runId, CancellationToken cancellation);
    Task<CollaborationView> AdmitAsync(ProjectId project, StartCollaborationRequest request, CancellationToken cancellation);
    Task<CollaborationView> AdmitAfterRepairAsync(ProjectId project, JobId cycleId, StartCollaborationRequest request, CancellationToken cancellation);
    Task<CollaborationView?> LatestAsync(ProjectId project, CancellationToken cancellation);
    Task<CollaborationView> GetAsync(ProjectId project, string id, CancellationToken cancellation);
    Task<CollaborationView> CancelAsync(ProjectId project, string id, ChangeCollaborationRequest request, CancellationToken cancellation);
    Task<CollaborationView> ResumeAsync(ProjectId project, string id, ChangeCollaborationRequest request, CancellationToken cancellation);
    Task RecoverAsync(CancellationToken cancellation);
}

public sealed class CollaborationService(ICollaborationStore store, IActivityNotifier notifier, ILogger<CollaborationService> logger, CollaborationDecisionService decisions, DelegatedReviewService dispatch, DelegatedRepairService repair, DelegatedTriageService triage, LineageRepairService lineage)
{
    public Task<CollaborationPreview> PreviewAsync(ProjectId project, string runId, CancellationToken cancellation) =>
        store.PreviewAsync(project, HexId.Require(runId), cancellation);

    public Task<CollaborationView?> LatestAsync(ProjectId project, CancellationToken cancellation) =>
        store.LatestAsync(project, cancellation);

    public Task<CollaborationView> GetAsync(ProjectId project, string id, CancellationToken cancellation) =>
        store.GetAsync(project, HexId.Require(id), cancellation);

    public async Task<CollaborationView> AdmitAsync(ProjectId project, StartCollaborationRequest request, CancellationToken cancellation) =>
        await NotifyAsync(project, await store.AdmitAsync(project, request, cancellation));

    public async Task<CollaborationView> AdmitAfterRepairAsync(ProjectId project, string cycleId, StartCollaborationRequest request,
        CancellationToken cancellation) =>
        await NotifyAsync(project, await store.AdmitAfterRepairAsync(project, JobId.Parse(cycleId), request, cancellation));

    public async Task<CollaborationView> CancelAsync(ProjectId project, string id, ChangeCollaborationRequest request, CancellationToken cancellation)
    {
        var view = await store.CancelAsync(project, HexId.Require(id), request, cancellation);
        await decisions.StopPendingAsync(project, view.Id);
        await dispatch.StopPendingAsync(project, view.Id);
        await repair.StopPendingAsync(project, view.Id);
        await triage.StopPendingAsync(project, view.Id);
        await lineage.StopPendingAsync(project, view.Id);
        return await NotifyAsync(project, view);
    }

    public async Task<CollaborationView> ResumeAsync(ProjectId project, string id, ChangeCollaborationRequest request, CancellationToken cancellation) =>
        await NotifyAsync(project, await store.ResumeAsync(project, HexId.Require(id), request, cancellation));

    private async Task<CollaborationView> NotifyAsync(ProjectId project, CollaborationView view)
    {
        try
        {
            await notifier.NotifyAsync(project, CancellationToken.None);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Collaboration notification failed after durable session {SessionId} committed.", view.Id);
        }

        return view;
    }
}
