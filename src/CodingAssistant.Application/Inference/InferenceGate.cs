using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.Inference;

/// <summary>What a local model request is for. Supplied by the host, never by a model.</summary>
public sealed record InferenceRequest(ProjectId ProjectId, AgentRole Role, string ReferenceId, string? SourceSha256,
    string Model)
{
    public CoordinationSourceRound? Coordination { get; init; }

    public CoordinationLeadRound? LeadCoordination { get; init; }
}

/// <summary>
/// Admission for every local model request (replaces v1's ambient <c>EngineeringProviderActivity</c>).
/// The caller gets a scheduler slot and a durable lease, and each step is recorded as activity:
/// queued, started, then accepted, stopped or cancelled. The gate records only lifecycle facts;
/// prompts and responses never pass through it.
/// </summary>
public sealed partial class InferenceGate(
    InferenceScheduler scheduler,
    IInferenceLeaseStore leases,
    IActivityWriter activity,
    IActivityNotifier notifier,
    TimeProvider clock,
    ILogger<InferenceGate> logger,
    ICoordinationSourceRounds? sourceAuthority = null)
{
    public async Task<InferenceSession> BeginAsync(InferenceRequest request, CancellationToken cancellation,
        Func<Task>? beforeQueued = null)
    {
        ModelName.Require(request.Model);
        if (request.Coordination is not null && request.LeadCoordination is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
        // Preserve the existing path unless AO4 has an adjacent observation to flush.
        var slot = await scheduler.AcquireAsync(cancellation, onQueued: beforeQueued is null
            ? () => RecordQueuedAsync(request)
            : async () =>
            {
                await beforeQueued();
                await RecordQueuedAsync(request);
            });
        try
        {
            var lease = InferenceLease.Start(request.ProjectId, request.Role, request.ReferenceId, request.SourceSha256,
                request.Model, clock.GetUtcNow());
            if (request.Coordination is { } round)
            {
                var authority = sourceAuthority ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
                var pins = await authority.ResolvePinsAsync(lease.ProjectId, cancellation);
                await leases.StartCoordinatedAsync(lease, Event(lease, "OllamaRequestStarted", round.AdmissionPayload()),
                    round, pins, cancellation);
            }
            else if (request.LeadCoordination is { } lead)
            {
                var authority = sourceAuthority ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
                var pins = await authority.ResolvePinsAsync(lease.ProjectId, cancellation);
                await leases.StartCoordinatedLeadAsync(lease, Event(lease, "OllamaRequestStarted", lead.AdmissionPayload()),
                    lead, pins, cancellation);
            }
            else
            {
                await leases.StartAsync(lease, Event(lease, "OllamaRequestStarted"), cancellation);
            }

            await NotifyAsync(lease.ProjectId);
            return new InferenceSession(this, lease, slot, cancellation, request.Coordination, request.LeadCoordination);
        }
        catch
        {
            slot.Dispose();
            throw;
        }
    }

    /// <summary>Marks leases left active by a previous process as Interrupted. Call at startup.</summary>
    public async Task RecoverAsync(CancellationToken cancellation)
    {
        var interrupted = await leases.InterruptActiveAsync(clock.GetUtcNow(), cancellation);
        foreach (var project in interrupted.Select(l => l.ProjectId).Distinct())
        {
            await NotifyAsync(project);
        }
    }

    internal async Task<bool> FinishAsync(InferenceLease lease, InferenceLeaseState state, string kind,
        string payloadJson = "{}", CoordinationSourceRound? round = null, CancellationToken cancellation = default)
    {
        bool finished;
        if (state == InferenceLeaseState.ResponseAccepted)
        {
            try
            {
                if (round is not null)
                {
                    var authority = sourceAuthority ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
                    var pins = await authority.ResolvePinsAsync(lease.ProjectId, cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    lease.Finish(state, clock.GetUtcNow());
                    finished = await leases.FinishCoordinatedAsync(lease, Event(lease, kind, payloadJson), round, pins,
                        cancellation);
                }
                else
                {
                    lease.Finish(state, clock.GetUtcNow());
                    finished = await leases.FinishAsync(lease, Event(lease, kind, payloadJson), CancellationToken.None);
                }
            }
            catch
            {
                // A rejected accepted-response finish must not leave an apparently active
                // provider request. Close only the original durable lease; never adopt its reply.
                try
                {
                    await leases.AbandonActiveAsync(lease, clock.GetUtcNow(), cancellation.IsCancellationRequested,
                        CancellationToken.None);
                    await NotifyAsync(lease.ProjectId);
                }
                catch (Exception error)
                {
                    LogFinishFailed(error, lease);
                }

                throw;
            }
        }
        else
        {
            lease.Finish(state, clock.GetUtcNow());
            finished = await leases.FinishAsync(lease, Event(lease, kind, payloadJson), CancellationToken.None);
        }

        await NotifyAsync(lease.ProjectId);
        return finished;
    }

    internal async Task<bool> FinishLeadAsync(InferenceLease lease, CoordinationLeadRound round,
        ResponseObservation? observation, CancellationToken cancellation)
    {
        try
        {
            var authority = sourceAuthority ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
            var pins = await authority.ResolvePinsAsync(lease.ProjectId, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (observation is null || observation.DigestBefore != round.Binding.ModelDigest ||
                observation.DigestAfter != round.Binding.ModelDigest || !Sha256Hex.IsValid(observation.ResponseSha256))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            lease.Observe(observation);
            lease.Finish(InferenceLeaseState.ResponseAccepted, clock.GetUtcNow());
            var accepted = await leases.FinishCoordinatedLeadAsync(lease, Event(lease, "OllamaResponseAccepted",
                round.CompletionPayload(observation.ResponseSha256)), round, pins, cancellation);
            await NotifyAsync(lease.ProjectId);
            return accepted;
        }
        catch
        {
            // A denied response must not leave an apparently active provider request
            // behind. Close only the original durable lease, never adopt its reply.
            try
            {
                await leases.AbandonCoordinatedLeadAsync(lease, round, clock.GetUtcNow(),
                    cancellation.IsCancellationRequested, CancellationToken.None);
                await NotifyAsync(lease.ProjectId);
            }
            catch (Exception error)
            {
                LogFinishFailed(error, lease);
            }

            throw;
        }
    }

    internal void LogFinishFailed(Exception exception, InferenceLease lease) => LogFinishFailedCore(exception, lease.Id);

    private async Task RecordQueuedAsync(InferenceRequest request)
    {
        await activity.AppendAsync(ActivityEvent.Create(request.ProjectId, "OllamaRequestQueued", clock.GetUtcNow(),
            new ActivityDetails(ActivityActors.From(request.Role), ReferenceType: "OllamaQueue",
                ReferenceId: request.ReferenceId, SourceSha256: request.SourceSha256, Model: request.Model)),
            CancellationToken.None);
        await NotifyAsync(request.ProjectId);
    }

    private ActivityEvent Event(InferenceLease lease, string kind, string payloadJson = "{}") =>
        ActivityEvent.Create(lease.ProjectId, kind, clock.GetUtcNow(), new ActivityDetails(
            ActivityActors.From(lease.Role), ReferenceType: "OllamaRequest", ReferenceId: lease.Id,
            SourceSha256: lease.SourceSha256, Model: lease.Model, PayloadJson: payloadJson));

    private async Task NotifyAsync(ProjectId project)
    {
        try
        {
            await notifier.NotifyAsync(project, CancellationToken.None);
        }
        catch (Exception exception)
        {
            LogNotifyFailed(exception, project.Value);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inference lease {LeaseId} could not be finished")]
    private partial void LogFinishFailedCore(Exception exception, string leaseId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Activity notification failed for project {ProjectId}")]
    private partial void LogNotifyFailed(Exception exception, string projectId);
}

/// <summary>
/// One admitted model request. Call <see cref="CompleteAsync"/> when the caller accepts the
/// response; disposing without completing records it as stopped, or cancelled if the request
/// was cancelled. Disposing always releases the scheduler slot.
/// </summary>
public sealed class InferenceSession : IAsyncDisposable
{
    private readonly InferenceGate _gate;
    private readonly IDisposable _slot;
    private readonly CancellationToken _cancellation;
    private readonly CoordinationSourceRound? _coordination;
    private readonly CoordinationLeadRound? _leadCoordination;
    private int _finished;

    internal InferenceSession(InferenceGate gate, InferenceLease lease, IDisposable slot, CancellationToken cancellation,
        CoordinationSourceRound? coordination = null, CoordinationLeadRound? leadCoordination = null)
    {
        _gate = gate;
        Lease = lease;
        _slot = slot;
        _cancellation = cancellation;
        _coordination = coordination;
        _leadCoordination = leadCoordination;
    }

    public InferenceLease Lease { get; }

    /// <summary>
    /// Records that the transport returned a response the caller accepted. Throws
    /// <see cref="ErrorCode.InferenceLeaseInterrupted"/> if the lease was interrupted meanwhile.
    /// </summary>
    public async Task CompleteAsync(ResponseObservation? observation = null)
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0)
        {
            return;
        }

        if (_leadCoordination is { } lead)
        {
            if (!await _gate.FinishLeadAsync(Lease, lead, observation, _cancellation))
            {
                throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
            }

            return;
        }

        if (observation is not null)
        {
            Lease.Observe(observation);
        }

        if (!await _gate.FinishAsync(Lease, InferenceLeaseState.ResponseAccepted, "OllamaResponseAccepted",
            round: _coordination, cancellation: _cancellation))
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }
    }

    /// <summary>Atomically bind auxiliary knowledge to the accepted chat receipt without replacing source identity.</summary>
    public async Task CompleteKnowledgeAsync(KnowledgeInferenceReceipt receipt, ResponseObservation observation)
    {
        _cancellation.ThrowIfCancellationRequested();
        if (_coordination is not null || _leadCoordination is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        receipt.RequireLease(Lease, observation);
        var payload = receipt.Payload();
        if (Interlocked.Exchange(ref _finished, 1) != 0)
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }

        Lease.Observe(observation);
        if (!await _gate.FinishAsync(Lease, InferenceLeaseState.ResponseAccepted, "OllamaResponseAccepted", payload,
            cancellation: _cancellation))
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }
    }

    /// <summary>Complete one native tool-only provider round; deliberately no candidate response hash.</summary>
    public async Task CompleteNativeToolAsync(NativeEngineerScope scope, NativeAtlasTurn turn, string digestBefore, string digestAfter)
    {
        _cancellation.ThrowIfCancellationRequested();
        var payload = turn.CompletionPayload(scope);
        if (Volatile.Read(ref _finished) != 0 || Lease.Id != turn.LeaseId ||
            Lease.ProjectId != scope.ProjectId || Lease.ReferenceId != scope.ReferenceId ||
            Lease.Role != AgentRole.SoftwareEngineer || Lease.Model != scope.Model || Lease.SourceSha256 != scope.SourceSha256 ||
            digestBefore != scope.ModelDigest || digestAfter != scope.ModelDigest)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        Lease.ObserveNativeTool(digestBefore, digestAfter);
        if (Interlocked.Exchange(ref _finished, 1) != 0 ||
            !await _gate.FinishAsync(Lease, InferenceLeaseState.ResponseAccepted, "OllamaNativeToolResponseAccepted", payload,
                _coordination, _cancellation))
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }
    }

    /// <summary>A coordinated qualified correction or text consultation has observed model identity,
    /// but deliberately no candidate response hash or source-write receipt.</summary>
    public async Task CompleteCoordinatedNonCandidateAsync(NativeEngineerScope scope)
    {
        _cancellation.ThrowIfCancellationRequested();
        var round = _coordination ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        scope.Validate();
        if (round.Job.Id != scope.JobId || round.Job.ProjectId != scope.ProjectId ||
            round.Authority.RunId != scope.RunId || round.WorkItemId != scope.WorkItemId ||
            round.SourceSha256 != scope.SourceSha256 || round.Authority.ModelDigest != scope.ModelDigest ||
            Lease.ReferenceId != scope.ReferenceId || Lease.SourceSha256 != scope.SourceSha256 ||
            Lease.Model != scope.Model || Interlocked.Exchange(ref _finished, 1) != 0)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        Lease.ObserveNonCandidate(scope.ModelDigest, scope.ModelDigest);
        if (!await _gate.FinishAsync(Lease, InferenceLeaseState.ResponseAccepted, "OllamaResponseAccepted",
            round.NonCandidatePayload(), round, _cancellation))
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }
    }

    /// <summary>Only a validated new-mode candidate receives the exact source-producing response receipt.</summary>
    public async Task CompleteQualifiedCandidateAsync(QualifiedEngineerCandidate candidate)
    {
        _cancellation.ThrowIfCancellationRequested();
        var payload = candidate.CompletionPayload();
        var scope = candidate.Scope;
        if (Lease.Id != candidate.LeaseId || Lease.ProjectId != scope.ProjectId ||
            Lease.Role != AgentRole.SoftwareEngineer || Lease.ReferenceId != scope.ReferenceId ||
            Lease.Model != scope.Model || Lease.SourceSha256 != scope.SourceSha256 ||
            Interlocked.Exchange(ref _finished, 1) != 0)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        Lease.Observe(new ResponseObservation(scope.ModelDigest, scope.ModelDigest, candidate.ResponseSha256));
        if (!await _gate.FinishAsync(Lease, InferenceLeaseState.ResponseAccepted, "OllamaResponseAccepted", payload,
            _coordination, _cancellation))
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (Interlocked.Exchange(ref _finished, 1) == 0)
            {
                var cancelled = _cancellation.IsCancellationRequested;
                await _gate.FinishAsync(Lease,
                    cancelled ? InferenceLeaseState.Cancelled : InferenceLeaseState.Stopped,
                    cancelled ? "OllamaRequestCancelled" : "OllamaRequestStopped",
                    cancellation: _cancellation);
            }
        }
        catch (Exception exception)
        {
            // Never mask the caller's original failure; restart recovery keeps the lease honest.
            _gate.LogFinishFailed(exception, Lease);
        }
        finally
        {
            _slot.Dispose();
        }
    }
}
