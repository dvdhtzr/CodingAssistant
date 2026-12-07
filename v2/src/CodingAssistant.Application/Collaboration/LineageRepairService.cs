using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.Collaboration;

public sealed record LineageRepairRequest(string? AuthorizationId, string? ProposalId, string? ProposalSha256,
    string? TriageSha256, int TriageRevision, IReadOnlyList<string>? Paths, int MaxAdmissions,
    string? ApprovalSha256 = null, string? Confirmation = null, bool AllowInScopeAdditionalConcerns = false);

public sealed record LineageRepairPreview(LineageRepairApproval Approval, string ApprovalSha256);

public sealed record LineageRepairView(LineageRepairApproval Approval, string ApprovalSha256, int Revision,
    DateTimeOffset ApprovedUtc, DateTimeOffset? RevokedUtc, IReadOnlyList<LineageAdmission> Admissions,
    LineageConvergenceDecision? Convergence, bool Current, string? Refusal,
    LineageCoordinationHandoff? CoordinationHandoff = null, IReadOnlyList<LineageChildReviewView>? ChildReviews = null,
    LineageChildInvestigationView? ChildInvestigation = null, LineageContinuationView? Continuation = null)
{
    public bool CanAdmitFirstRepair => Current && Admissions.Count == 0 && Convergence?.State == "Ready";
    // This reports a currently eligible coordination operation, not source-write permission.
    public bool AutomaticContinuationEnabled => Current && Continuation?.State is "Eligible" or "DecisionInFlight" or "DecisionAccepted";
    public bool SourceWriteAuthorized => false;
    public bool Verified => false;
    public bool ExecutionEnabled => false;
}

public interface ILineageRepairStore
{
    Task<LineageRepairPreview> PreviewAsync(ProjectId project, string sessionId, LineageRepairRequest request,
        CancellationToken cancellation);
    Task<LineageRepairView> ApproveAsync(ProjectId project, string sessionId, LineageRepairRequest request,
        CancellationToken cancellation);
    Task<LineageRepairView> GetAsync(ProjectId project, string id, CancellationToken cancellation);
    Task<LineageRepairView> RevokeAsync(ProjectId project, string id, ChangeCollaborationRequest request,
        CancellationToken cancellation);
    Task<IReadOnlyList<string>> ForSessionAsync(ProjectId project, string sessionId, CancellationToken cancellation);
    Task<bool> HandoffAfterRecheckAsync(ProjectId project, JobId recheckId, string? bindingSha256, CancellationToken cancellation);
}

public sealed class LineageRepairService(ILineageRepairStore store, RepairCycleService cycles,
    IRepairRecheckStore rechecks, JobRunner jobs, ILogger<LineageRepairService> logger)
{
    public Task<LineageRepairPreview> PreviewAsync(ProjectId project, string sessionId, LineageRepairRequest request,
        CancellationToken cancellation) => store.PreviewAsync(project, HexId.Require(sessionId), request, cancellation);

    public Task<LineageRepairView> ApproveAsync(ProjectId project, string sessionId, LineageRepairRequest request,
        CancellationToken cancellation) => store.ApproveAsync(project, HexId.Require(sessionId), request, cancellation);

    public Task<LineageRepairView> GetAsync(ProjectId project, string id, CancellationToken cancellation) =>
        store.GetAsync(project, HexId.Require(id), cancellation);

    public Task<IReadOnlyList<string>> ForSessionAsync(ProjectId project, string sessionId, CancellationToken cancellation) =>
        store.ForSessionAsync(project, HexId.Require(sessionId), cancellation);

    public async Task<LineageRepairView> RevokeAsync(ProjectId project, string id, ChangeCollaborationRequest request,
        CancellationToken cancellation)
    {
        var view = await store.RevokeAsync(project, HexId.Require(id), request, cancellation);
        await StopAsync(project, view);
        return view;
    }

    internal async Task StopPendingAsync(ProjectId project, string sessionId)
    {
        try
        {
            foreach (var id in await store.ForSessionAsync(project, sessionId, CancellationToken.None))
            {
                await StopAsync(project, await store.GetAsync(project, id, CancellationToken.None));
            }
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Lineage cancellation signal failed for session {SessionId}.", sessionId);
        }
    }

    private async Task StopAsync(ProjectId project, LineageRepairView view)
    {
        if (view.Admissions.LastOrDefault() is not { } admission)
        {
            return;
        }

        try
        {
            var cycle = await cycles.GetAsync(project, admission.JobId, CancellationToken.None);
            if (cycle.RunStatus == "Running")
            {
                await cycles.CancelAsync(project, admission.JobId, CancellationToken.None);
            }
            var recheck = await rechecks.LatestAsync(project, JobId.Parse(admission.JobId), CancellationToken.None);
            if (recheck is { State: "Queued" or "Admitted" or "Running" })
            {
                await jobs.CancelAsync(JobId.Parse(recheck.Id), CancellationToken.None);
            }
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Lineage stop signal failed for repair {JobId}.", admission.JobId);
        }
    }

    public Task<RepairCycleView> AdmitAsync(ProjectId project, string sessionId, DelegatedRepairRequest request,
        CancellationToken cancellation) => cycles.AdmitDelegatedAsync(project, HexId.Require(sessionId),
            request with { Lineage = true }, cancellation);
}
