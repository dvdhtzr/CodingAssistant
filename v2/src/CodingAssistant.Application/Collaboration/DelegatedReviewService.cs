using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.Collaboration;

public sealed record DelegatedReviewView(string ReviewId, string DecisionId, long MessageSequence, string Reviewer,
    string ReviewState, string JobState, string? ErrorCode)
{
    public bool Verified => false;
    public bool RepairAuthorized => false;
    public bool ExecutionEnabled => false;
}

public sealed record DelegatedReviewAdmission(JobId Id, bool Created);

public interface IDelegatedReviewStore
{
    Task<DelegatedReviewOrigin> CaptureAsync(ProjectId project, string sessionId, JobId decisionId, CancellationToken cancellation);
    Task<DelegatedReviewAdmission> AdmitAsync(DelegatedReviewOrigin origin, string model, string digest,
        DateTimeOffset now, CancellationToken cancellation);
    Task<IReadOnlyList<DelegatedReviewView>> ListAsync(ProjectId project, string sessionId, CancellationToken cancellation);
}

public sealed class DelegatedReviewService(IDelegatedReviewStore store, ILeadReviewStore reviews, JobRunner jobs,
    IModelCatalog catalog, ModelDefaults defaults, TimeProvider clock, ILogger<DelegatedReviewService> logger)
{
    // Called only after a committed decision, or explicit owner continuation of that exact decision.
    public async Task<DelegatedReviewView> DispatchAsync(ProjectId project, string sessionId, string decisionId,
        CancellationToken cancellation)
    {
        var id = JobId.Parse(decisionId);
        var origin = await store.CaptureAsync(project, HexId.Require(sessionId), id, cancellation);
        var model = Domain.Inference.ModelName.Require(origin.Reviewer == AgentRole.QaEngineer ? defaults.Qa : defaults.Reviewer);
        if (!(await catalog.ListAsync(cancellation)).Contains(model, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.ModelNotInstalled);
        }

        var digest = await catalog.DigestAsync(model, cancellation);
        if (!Sha256Hex.IsValid(digest))
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        var admission = await store.AdmitAsync(origin, model, digest!, clock.GetUtcNow(), cancellation);
        if (admission.Created)
        {
            await jobs.SchedulePersistedAsync(admission.Id, CancellationToken.None);
        }

        return (await store.ListAsync(project, sessionId, cancellation)).Single(r => r.ReviewId == admission.Id.Value);
    }

    internal async Task DispatchAfterDecisionAsync(JobContext job, CommunicationReceipt receipt, CancellationToken cancellation)
    {
        if (DelegatedReviewDispatch.Target(receipt.Proposal) is null)
        {
            return;
        }

        try
        {
            _ = await DispatchAsync(receipt.Proposal.Context.ProjectId, receipt.SessionId!, job.Id.Value, cancellation);
        }
        catch (Exception error)
        {
            // The accepted message is retained. No retry or fabricated review receipt. The owner can inspect
            // the absence of a review and explicitly continue an unconsumed current decision.
            logger.LogWarning(error, "Review dispatch not completed for accepted decision {JobId}.", job.Id);
        }
    }

    public Task<IReadOnlyList<DelegatedReviewView>> ListAsync(ProjectId project, string sessionId, CancellationToken cancellation) =>
        store.ListAsync(project, HexId.Require(sessionId), cancellation);

    internal async Task StopPendingAsync(ProjectId project, string sessionId)
    {
        try
        {
            foreach (var review in await store.ListAsync(project, sessionId, CancellationToken.None))
            {
                if (review.ReviewState == nameof(LeadReviewState.Running))
                {
                    var role = Enum.Parse<AgentRole>(review.Reviewer);
                    var id = JobId.Parse(review.ReviewId);
                    await reviews.StopAsync(project, id, LeadReviewState.Cancelled, null, clock.GetUtcNow(),
                        CancellationToken.None, role);
                    await jobs.CancelAsync(id, CancellationToken.None);
                }
            }
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Review stop signal failed for session {SessionId}.", sessionId);
        }
    }
}
