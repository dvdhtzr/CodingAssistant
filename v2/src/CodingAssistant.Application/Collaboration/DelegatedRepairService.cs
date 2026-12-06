using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.Collaboration;

public sealed record PreviewRepairGrantRequest(string? GrantId, IReadOnlyList<string>? Paths);
public sealed record ApproveRepairGrantRequest(string? GrantId, IReadOnlyList<string>? Paths, string? BindingSha256, string? Confirmation);
public sealed record DelegatedRepairGrantPreview(DelegatedRepairGrantBinding Binding, string BindingSha256);
public sealed record DelegatedRepairGrantView(DelegatedRepairGrantBinding Binding, string BindingSha256, int Revision,
    string? ConsumedJobId, string? AdmissionSha256, DateTimeOffset ApprovedUtc, DateTimeOffset? ConsumedUtc,
    DateTimeOffset? RevokedUtc, bool CanAdmit)
{
    public string State => RevokedUtc is not null ? "Revoked" : ConsumedJobId is not null ? "Consumed" : "Approved";
    public bool ExecutionEnabled => false;
}

/// <summary>Names the exact committed decision and classified proposal; no ownerAuthorized shortcut.</summary>
public sealed record DelegatedRepairRequest(string? GrantId, string? GrantSha256, string? DecisionId, string? ProposalId,
    string? ProposalSha256, string? TriageSha256, int TriageRevision, IReadOnlyList<string>? Paths, bool Lineage = false);

public interface IDelegatedRepairGrantStore
{
    Task<DelegatedRepairGrantPreview> PreviewAsync(ProjectId project, string sessionId, PreviewRepairGrantRequest request,
        CancellationToken cancellation);
    Task<DelegatedRepairGrantView> ApproveAsync(ProjectId project, string sessionId, ApproveRepairGrantRequest request,
        CancellationToken cancellation);
    Task<IReadOnlyList<DelegatedRepairGrantView>> ListAsync(ProjectId project, string sessionId, CancellationToken cancellation);
    Task<DelegatedRepairGrantView> RevokeAsync(ProjectId project, string sessionId, string grantId,
        ChangeCollaborationRequest request, CancellationToken cancellation);
}

public sealed class DelegatedRepairService(IDelegatedRepairGrantStore grants, RepairCycleService cycles,
    IActivityNotifier notifier, ILogger<DelegatedRepairService> logger)
{
    public Task<DelegatedRepairGrantPreview> PreviewAsync(ProjectId project, string sessionId, PreviewRepairGrantRequest request,
        CancellationToken cancellation) => grants.PreviewAsync(project, HexId.Require(sessionId), request, cancellation);

    public async Task<DelegatedRepairGrantView> ApproveAsync(ProjectId project, string sessionId, ApproveRepairGrantRequest request,
        CancellationToken cancellation)
    {
        var grant = await grants.ApproveAsync(project, HexId.Require(sessionId), request, cancellation);
        await NotifyAsync(project);
        return grant;
    }

    public Task<IReadOnlyList<DelegatedRepairGrantView>> ListAsync(ProjectId project, string sessionId, CancellationToken cancellation) =>
        grants.ListAsync(project, HexId.Require(sessionId), cancellation);

    public async Task<DelegatedRepairGrantView> RevokeAsync(ProjectId project, string sessionId, string grantId,
        ChangeCollaborationRequest request, CancellationToken cancellation)
    {
        var grant = await grants.RevokeAsync(project, HexId.Require(sessionId), HexId.Require(grantId), request, cancellation);
        await StopConsumedAsync(project, grant);
        await NotifyAsync(project);
        return grant;
    }

    public Task<RepairCycleView> AdmitAsync(ProjectId project, string sessionId, DelegatedRepairRequest request,
        CancellationToken cancellation) => cycles.AdmitDelegatedAsync(project, HexId.Require(sessionId), request with { Lineage = false }, cancellation);

    internal async Task StopPendingAsync(ProjectId project, string sessionId)
    {
        try
        {
            foreach (var grant in await grants.ListAsync(project, sessionId, CancellationToken.None))
            {
                await StopConsumedAsync(project, grant);
            }
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Repair stop signal failed for session {SessionId}.", sessionId);
        }
    }

    private async Task StopConsumedAsync(ProjectId project, DelegatedRepairGrantView grant)
    {
        if (grant.ConsumedJobId is not { } cycle)
        {
            return;
        }

        try
        {
            await cycles.CancelAsync(project, cycle, CancellationToken.None);
        }
        catch (Exception error)
        {
            // Grant/session invalidation has already committed; the source transaction still refuses late writes.
            logger.LogWarning(error, "Repair stop signal failed for grant {GrantId}.", grant.Binding.GrantId);
        }
    }

    private async Task NotifyAsync(ProjectId project)
    {
        try
        {
            await notifier.NotifyAsync(project, CancellationToken.None);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Repair authorization notification failed after durable commit.");
        }
    }
}
