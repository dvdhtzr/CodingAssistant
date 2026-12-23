using System.Text.Json.Serialization;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.Collaboration;

/// <summary>Request one bounded decision under an already admitted owner-approved session, not a write grant.</summary>
public sealed record StartCollaborationDecisionRequest(string? RequestId, int ExpectedRevision, string? BindingSha256,
    long AssignmentSequence);

/// <summary>Durable job payload contains only identity and hashes. Evidence is reconstructed on every admission.</summary>
public sealed record CollaborationDecisionBinding(string SessionId, int SessionRevision, string SessionBindingSha256,
    CommunicationContext Context, string Model, string ModelDigest, string EvidenceSha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LineageContinuationIntent? Continuation = null);

public sealed record CollaborationDecisionView(string Id, string SessionId, int SessionRevision, string RequestId,
    long AssignmentSequence, string JobState, string? ErrorCode, long? MessageSequence,
    DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc, string ReviewDispatchState = "NotRequested", string? ReviewId = null,
    string? HostReason = null)
{
    public string Outcome => MessageSequence is not null ? "DecisionCommitted" :
        JobState == "Succeeded" ? "MissingDecisionEvidence" : JobState;
    public bool RepairAuthorized => false;
    public bool ExecutionEnabled => false;
    public bool Verified => false;
}

public sealed record CollaborationDecisionAdmission(JobId Id, bool Schedule);

public interface ICollaborationDecisionStore
{
    Task<CollaborationDecisionAdmission> AdmitAsync(ProjectId project, string sessionId, StartCollaborationDecisionRequest request,
        string model, string digest, CancellationToken cancellation);
    Task<TechnicalLeadCommunicationRequest> RequireAsync(JobContext job, bool running, CancellationToken cancellation);
    Task<IReadOnlyList<CollaborationDecisionView>> ListAsync(ProjectId project, string sessionId, CancellationToken cancellation);
    Task<IReadOnlyList<JobId>> PendingAsync(ProjectId project, string sessionId, CancellationToken cancellation);
}

public sealed class CollaborationDecisionService(ICollaborationDecisionStore store, RoleModelService models,
    IModelCatalog catalog, JobRunner jobs, ILogger<CollaborationDecisionService> logger)
{
    public const string JobKind = "collaboration.decision";
    public const int MaxDecisionsPerSession = 8;
    public const int MaxDecisionsPerProject = 1600;

    public async Task<CollaborationDecisionView> StartAsync(ProjectId project, string sessionId,
        StartCollaborationDecisionRequest request, CancellationToken cancellation)
    {
        _ = HexId.Require(sessionId);
        _ = HexId.Require(request.RequestId);
        if (request.ExpectedRevision < 1 || request.AssignmentSequence < 1 || !Sha256Hex.IsValid(request.BindingSha256))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var model = await models.InstalledAsync(project, AgentRole.TechnicalLead, cancellation);
        var digest = await catalog.DigestAsync(model, cancellation);
        if (!Sha256Hex.IsValid(digest))
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        var admitted = await store.AdmitAsync(project, sessionId, request, model, digest!, cancellation);
        if (admitted.Schedule)
        {
            await jobs.SchedulePersistedAsync(admitted.Id, CancellationToken.None);
        }

        return (await store.ListAsync(project, sessionId, cancellation)).Single(v => v.Id == admitted.Id.Value);
    }

    public Task<IReadOnlyList<CollaborationDecisionView>> ListAsync(ProjectId project, string sessionId,
        CancellationToken cancellation) => store.ListAsync(project, HexId.Require(sessionId), cancellation);

    // The session epoch is revoked durably before this best-effort signal. Late publication must fail even
    // if a provider ignores cancellation or a notification fails.
    internal async Task StopPendingAsync(ProjectId project, string sessionId)
    {
        try
        {
            foreach (var id in await store.PendingAsync(project, sessionId, CancellationToken.None))
            {
                await jobs.CancelAsync(id, CancellationToken.None);
            }
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Decision cancellation signal failed for stopped session {SessionId}.", sessionId);
        }
    }
}

public sealed class CollaborationDecisionHandler(ICollaborationDecisionStore store, ITechnicalLeadCommunication agent,
    IAgentCommunicationStore communications, RoleModelService models, IModelCatalog catalog, IActivityNotifier notifier,
    ILogger<CollaborationDecisionHandler> logger, Lazy<DelegatedReviewService> dispatch, Lazy<LineageContinuationService> continuation) : IJobHandler
{
    public string Kind => CollaborationDecisionService.JobKind;

    public async Task<ErrorCode?> AdmitAsync(JobContext job, CancellationToken cancellation)
    {
        var request = await store.RequireAsync(job, running: false, cancellation);
        await RequireModelAsync(request, cancellation);
        return null;
    }

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var request = await store.RequireAsync(job, running: true, cancellation);
        await RequireModelAsync(request, cancellation);
        var receipt = request.OnlyStep is { } only
            ? await communications.PublishHostStepAsync(job, only, HostStepReasons.OnlyStep, cancellation)
            : await AskModelAsync(job, request, cancellation);
        if (job.Payload<CollaborationDecisionBinding>().Continuation is null)
        {
            await dispatch.Value.DispatchAfterDecisionAsync(job, receipt, cancellation);
        }
        // The committed receipt is authoritative even if the host crashes before marking the job succeeded.
        try
        {
            await notifier.NotifyAsync(request.Context.ProjectId, CancellationToken.None);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Decision notification failed after job {JobId} committed its message.", job.Id);
        }

        return JobOutcome.Success;
    }

    private async Task<CommunicationReceipt> AskModelAsync(JobContext job, TechnicalLeadCommunicationRequest request,
        CancellationToken cancellation)
    {
        CommunicationSubmission? submission = null;
        var reason = HostStepReasons.RepliesRejected;
        try
        {
            submission = await agent.ProposeAsync(request with
            {
                RequireCurrentAsync = async token =>
                {
                    var current = await store.RequireAsync(job, running: true, token);
                    await RequireModelAsync(current, token);
                },
            }, cancellation);
        }
        catch (DomainException failed) when (failed.Error == ErrorCode.ModelOutputRejected ||
            failed.Error == ErrorCode.ModelOutputTruncated || failed.Error == ErrorCode.ModelOutputAborted ||
            failed.Error == ErrorCode.ModelThinkingOnly ||
            failed.Error == ErrorCode.LocalModelUnavailable)
        {
            // An absent or changed model still fails the job below. Otherwise the model answered badly or not at all.
            reason = failed.Error == ErrorCode.LocalModelUnavailable ? HostStepReasons.NoAnswer : HostStepReasons.RepliesRejected;
        }

        cancellation.ThrowIfCancellationRequested();
        await RequireModelAsync(request, cancellation);
        if (submission is not null)
        {
            return await communications.PublishDecisionAsync(job, submission, cancellation);
        }

        // Read the evidence again: the reviews may have moved on while the model was working.
        var current = await store.RequireAsync(job, running: true, cancellation);
        logger.LogWarning("Host chose the next step for decision {JobId}: {Reason}.", job.Id, reason);
        return await communications.PublishHostStepAsync(job, current.HostSteps[0], reason, cancellation);
    }

    public bool HasNextStep(JobContext job) =>
        job.ProjectId is not null && job.Payload<CollaborationDecisionBinding>().Continuation is not null;

    public async Task AfterSucceededAsync(JobContext job, CancellationToken cancellation)
    {
        if (job.Payload<CollaborationDecisionBinding>().Continuation is { } intent && job.ProjectId is { } project)
        {
            await continuation.Value.AdmitAfterDecisionAsync(project, job.Id, intent.SessionId, cancellation);
        }
    }

    private async Task RequireModelAsync(TechnicalLeadCommunicationRequest request, CancellationToken cancellation)
    {
        if (await models.InstalledAsync(request.Context.ProjectId, AgentRole.TechnicalLead, cancellation) != request.Model ||
            await catalog.DigestAsync(request.Model, cancellation) != request.ModelDigest)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }
    }
}
