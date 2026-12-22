using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Agents;

/// <summary>The verdict on one candidate response.</summary>
public abstract record AgentVerdict<T>
{
    private AgentVerdict()
    {
    }

    /// <summary>The response is valid.</summary>
    public sealed record Accept(T Value) : AgentVerdict<T>;

    /// <summary>Ask again with this correction appended as a user message (never the rejected text).</summary>
    public sealed record Retry(string Correction) : AgentVerdict<T>
    {
        public string? RejectionCategory { get; init; }
    }

    /// <summary>
    /// The model asked the host for read-only information; continue with this host result appended. A
    /// consultation does not use a correction attempt but is capped by <see cref="AgentContract{T}.MaxConsultations"/>.
    /// </summary>
    public sealed record Consult(string HostResult) : AgentVerdict<T>
    {
        public AtlasInspection? Inspection { get; init; }

        internal string? ActualResultJson { get; init; }
    }
}

/// <summary>
/// The operation-specific part of an agent call: how to read and validate a candidate, how many
/// attempts are allowed, and what to tell the model after a rejection. <see cref="Evaluate"/> may
/// throw a <see cref="DomainException"/> to stop (for example on a final invalid attempt).
/// <see cref="OnTransportRejection"/> returns a correction to retry with, or null to stop.
/// Contracts never see the inference gate or the transport.
/// </summary>
public sealed record AgentContract<T>(
    string Name,
    int MaxAttempts,
    Func<string, int, Task<AgentVerdict<T>>> Evaluate,
    Func<ErrorCode, int, Task<string?>> OnTransportRejection)
{
    /// <summary>Host consultations allowed in one run of the contract; one more is <see cref="ErrorCode.AtlasToolLimit"/>.</summary>
    public int MaxConsultations { get; init; }
}

/// <summary>
/// Runs a contract (ADR V2-001 §6.6): call, evaluate, then accept or append a correction and retry
/// within the contract's attempt limit. Each rejection is logged with its phase and code only.
/// Rejected text is never persisted or fed back. Running out of attempts is
/// <see cref="ErrorCode.ModelOutputRejected"/>.
/// </summary>
public sealed partial class AgentPipeline(IAgentInvoker invoker, ILogger<AgentPipeline> logger,
    OperationalTrace? observer = null, IProtectedRoundCapture? protectedCapture = null,
    RoleObservationCoverage? roleCoverage = null)
{
    private static readonly HashSet<ErrorCode> RetryableTransport =
        [ErrorCode.ModelOutputRejected, ErrorCode.ModelOutputTruncated, ErrorCode.ModelThinkingOnly];

    internal bool ObservesInitialEngineer => observer is not null;

    public async Task<T> RunAsync<T>(AgentContract<T> contract, AgentCall call, CancellationToken cancellation,
        RoleKnowledgeInvocation? knowledge = null, Action<ObservedAcceptedTransport>? observeAcceptedCandidate = null,
        OrdinaryArtifactObservation? artifactObservation = null, Action<AcceptedAgentReply>? acceptReceipt = null)
    {
        using var timing = Ao4PerformanceDiagnostics.Start("invocation.pipeline");
        if (knowledge is not null)
        {
            if (call.Coordination is not null || call.SourceCoordination is not null || call.LeadCoordination is not null)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            call = knowledge.Compose(call);
        }

        if (call.SourceCoordination is { } source)
        {
            source.RequireCall(call);
        }

        call.LeadCoordination?.RequireCall(call);

        // Preserve the qualified initial SE capture scope. AO4 adds metadata-only
        // traces for other contracts under separate observation availability.
        var initialEngineer = call.Role == AgentRole.SoftwareEngineer &&
            call.Purpose == AgentPurpose.SoftwareEngineer && contract.Name == "software-engineer.implement";
        AgentTraceContext? trace = observer is not null && (initialEngineer || roleCoverage is not null)
            ? new AgentTraceContext(Guid.NewGuid().ToString("N"), 0, 0)
            : null;
        if (trace is not null && roleCoverage is not null)
        {
            trace = trace with
            {
                Operation = RoleObservationCoverage.PipelineOperation(call, contract.Name),
                Path = AgentObservationPath.Pipeline,
                BatchAdjacentObservations = invoker is AgentInvoker && (!initialEngineer || protectedCapture is null),
                ContractMaxAttempts = contract.MaxAttempts,
                ContractMaxConsultations = contract.MaxConsultations,
                RoleContext = RoleObservationCoverage.Context(call, RoleObservationCoverage.PipelineOperation(call, contract.Name)),
            };
            if (!initialEngineer)
            {
                trace.ObservationHealth.SuppressCapture();
            }
        }

        var messages = call.Messages.ToList();
        var consultations = 0;
        var manifest = trace is null ? null : call.ContextManifest;
        void AppendCategory(string category)
        {
            if (manifest is not null)
            {
                manifest = manifest with { Categories = [.. manifest.Categories, category] };
            }

            if (trace?.RoleContext is { } categories)
            {
                trace = trace with { RoleContext = [.. categories, category] };
            }
        }

        Task RecordAsync(OperationalTraceStage stage) => trace is null || observer is null
            ? Task.CompletedTask
            : observer.RecordAsync(call, trace, stage);

        Task RecordDecisionAsync(OperationalTraceStage stage, OperationalDecision decision) => trace is null || observer is null
            ? Task.CompletedTask
            : observer.RecordDecisionAsync(call, trace, stage, decision);

        if (contract.MaxAttempts < 1)
        {
            await RecordAsync(OperationalTraceStage.InvocationStarted);
        }

        try
        {
            for (var attempt = 1; attempt <= contract.MaxAttempts; attempt++)
            {
                if (trace is not null)
                {
                    trace = trace with { Round = trace.Round + 1, Attempt = attempt };
                }

                using var roundTiming = Ao4PerformanceDiagnostics.Start("invocation.round");
                ObservedAcceptedTransport? observed = null;
                ObservedOrdinaryLease? ordinary = null;
                var roundCall = call with
                {
                    Messages = [.. messages],
                    Trace = trace,
                    ContextManifest = manifest,
                    ObserveAcceptedTransport = roleCoverage is not null && observeAcceptedCandidate is not null
                        ? value => observed = value : null,
                    ObserveOrdinaryLease = trace?.Operation is not null && artifactObservation is not null
                        ? value => ordinary = value : null,
                };
                if (trace is not null && observer is not null)
                {
                    if (trace.Round == 1)
                    {
                        await observer.RecordInitialRoundAsync(call, roundCall, trace);
                    }
                    else
                    {
                        await observer.RecordAsync(roundCall, trace, OperationalTraceStage.RoundStarted);
                    }
                }

                string text;
                AcceptedAgentReply? receipt = null;
                try
                {
                    if (roundCall.LeadCoordination is { } leadRound)
                    {
                        leadRound.RequireCall(roundCall);
                        await leadRound.RequireCurrentAsync(cancellation);
                        var bound = invoker as IReceiptBoundAgentInvoker ?? throw new DomainException(ErrorCode.InvalidState);
                        receipt = await bound.InvokeBoundAsync(roundCall, leadRound.Round.Binding.ModelDigest,
                            cancellation, leadRound.RequireCurrentAsync);
                        text = receipt.Text;
                    }
                    else if (roundCall.SourceCoordination is { } sourceRound)
                    {
                        sourceRound.RequireCall(roundCall);
                        await sourceRound.RequireCurrentAsync(cancellation);
                        var bound = invoker as IReceiptBoundAgentInvoker ?? throw new DomainException(ErrorCode.InvalidState);
                        receipt = await bound.InvokeBoundAsync(roundCall, sourceRound.Round.Authority.ModelDigest,
                            cancellation, sourceRound.RequireCurrentAsync);
                        text = receipt.Text;
                    }
                    else if (roundCall.Coordination is { } coordination)
                    {
                        await coordination.RequireCurrentAsync(cancellation);
                        var bound = invoker as IReceiptBoundAgentInvoker ?? throw new DomainException(ErrorCode.InvalidState);
                        receipt = await bound.InvokeBoundAsync(roundCall, coordination.Input.ModelDigest,
                            cancellation, roundCall.RequireCurrentAsync);
                        text = receipt.Text;
                    }
                    else if (acceptReceipt is not null && knowledge is null)
                    {
                        // The caller publishes against the exact lease, so every attempt is pinned to its model.
                        var bound = invoker as IReceiptBoundAgentInvoker ?? throw new DomainException(ErrorCode.InvalidState);
                        receipt = await bound.InvokeBoundAsync(roundCall,
                            roundCall.ExpectedModelDigest ?? throw new DomainException(ErrorCode.InvalidInput),
                            cancellation, roundCall.RequireCurrentAsync);
                        text = receipt.Text;
                    }
                    else if (knowledge is null)
                    {
                        text = await invoker.InvokeAsync(roundCall, cancellation);
                    }
                    else
                    {
                        var bound = invoker as IReceiptBoundAgentInvoker ?? throw new DomainException(ErrorCode.InvalidState);
                        receipt = await bound.InvokeBoundAsync(roundCall, knowledge.Context.Scope.ModelDigest,
                            cancellation, roundCall.RequireCurrentAsync);
                        text = receipt.Text;
                    }
                    await RecordAsync(OperationalTraceStage.TransportReturned);
                }
                catch (DomainException rejected) when (RetryableTransport.Contains(rejected.Error))
                {
                    await RecordDecisionAsync(OperationalTraceStage.TransportRejected,
                        OperationalDecision.Transport(rejected.Error, attempt == contract.MaxAttempts ? false : null));
                    LogRejected(contract.Name, attempt, "transport", rejected.Error.Code);
                    var recovery = await contract.OnTransportRejection(rejected.Error, attempt);
                    if (recovery is null || attempt == contract.MaxAttempts)
                    {
                        throw;
                    }

                    messages.Add(new AgentMessage(AgentSpeaker.User, recovery));
                    AppendCategory("TransportCorrection");
                    await RecordDecisionAsync(OperationalTraceStage.CorrectionAppended,
                        new OperationalDecision("Transport", "CorrectionAppended", WillRetry: true));
                    continue;
                }

                var evaluation = contract.Evaluate(text, attempt);
                if (!evaluation.IsCompleted && trace is not null && observer is not null)
                {
                    await observer.FlushAsync(call, trace);
                }

                switch (await evaluation)
                {
                    case AgentVerdict<T>.Accept accepted:
                        if (roundCall.LeadCoordination is { } leadCandidate)
                        {
                            await leadCandidate.RequireCurrentAsync(cancellation);
                            await leadCandidate.AcceptAsync(receipt ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
                                cancellation);
                        }

                        if (roundCall.SourceCoordination is { } sourceCandidate)
                        {
                            await sourceCandidate.RequireCurrentAsync(cancellation);
                            sourceCandidate.Accept(receipt ?? throw new DomainException(ErrorCode.DelegationNotAuthorized));
                        }

                        if (roundCall.Coordination is { } current)
                        {
                            await current.RequireCurrentAsync(cancellation);
                            current.Accept(receipt ?? throw new DomainException(ErrorCode.DelegationNotAuthorized));
                        }

                        if (knowledge is not null)
                        {
                            if (trace is not null && observer is not null)
                            {
                                await observer.FlushAsync(call, trace);
                            }

                            await knowledge.RequireCurrentAsync(cancellation);
                            knowledge.Accept(receipt ?? throw new DomainException(ErrorCode.InvalidState));
                        }

                        acceptReceipt?.Invoke(receipt ?? throw new DomainException(ErrorCode.InvalidState));
                        await RecordDecisionAsync(OperationalTraceStage.CandidateAccepted,
                            new OperationalDecision("Validation", "Accepted"));
                        if (observed is not null && observeAcceptedCandidate is not null)
                        {
                            try
                            {
                                observeAcceptedCandidate(observed);
                            }
                            catch (Exception)
                            {
                                // Metadata collection is optional and not contract authority.
                            }
                        }

                        if (ordinary is not null && trace is { Operation: not null } && !trace.ObservationHealth.WritesSuppressed)
                        {
                            artifactObservation?.Accept(call, trace, ordinary);
                        }

                        return accepted.Value;
                    case AgentVerdict<T>.Retry retry:
                        LogRejected(contract.Name, attempt, "validation", ErrorCode.ModelOutputRejected.Code);
                        var willRetry = attempt < contract.MaxAttempts;
                        var rejection = OperationalDecision.Rejected("Validation", retry.RejectionCategory, willRetry);
                        if (contract.Name == "software-engineer.repair")
                        {
                            LogRepairRejection(attempt, rejection.Category ?? "UNCLASSIFIED", willRetry);
                        }
                        if (willRetry)
                        {
                            messages.Add(new AgentMessage(AgentSpeaker.User, retry.Correction));
                            AppendCategory("ContractCorrection");
                            if (trace is not null && observer is not null)
                            {
                                await observer.RecordValidationCorrectionAsync(call, trace, rejection);
                            }
                        }
                        else
                        {
                            await RecordDecisionAsync(OperationalTraceStage.ValidationRejected, rejection);
                        }

                        break;
                    case AgentVerdict<T>.Consult consult:
                        if (++consultations > contract.MaxConsultations)
                        {
                            throw new DomainException(ErrorCode.AtlasToolLimit);
                        }

                        messages.Add(new AgentMessage(AgentSpeaker.User, consult.HostResult));
                        AppendCategory("AtlasConsultation");
                        await RecordDecisionAsync(OperationalTraceStage.ConsultationAppended,
                            OperationalDecision.Consulted(consult.Inspection, consultations, contract.MaxConsultations));
                        if (protectedCapture is not null && trace is not null &&
                            trace.ObservationHealth.CaptureForRound(trace.Round) is { } captured &&
                            consult.Inspection is { } inspection && consult.ActualResultJson is { } resultJson)
                        {
                            try
                            {
                                using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                                budget.CancelAfter(TimeSpan.FromSeconds(1));
                                if (!await protectedCapture.RecordConsultationAsync(roundCall, captured.LeaseId, captured.Policy,
                                    consultations, inspection, text, resultJson, budget.Token))
                                {
                                    trace.ObservationHealth.SuppressCapture();
                                }
                            }
                            catch (Exception)
                            {
                                trace.ObservationHealth.SuppressCapture();
                            }
                        }

                        attempt--; // A consultation is not a failed attempt.
                        break;
                }
            }

            throw new DomainException(ErrorCode.ModelOutputRejected);
        }
        catch (OperationCanceledException)
        {
            await RecordAsync(OperationalTraceStage.InvocationCancelled);
            throw;
        }
        catch (DomainException stopped)
        {
            await RecordDecisionAsync(OperationalTraceStage.InvocationStopped,
                new OperationalDecision("Invocation", "Stopped", roleCoverage is not null
                    ? OperationalDecision.RoleStopCode(stopped.Error) : OperationalDecision.SafeCode(stopped.Error)));
            throw;
        }
        catch
        {
            await RecordDecisionAsync(OperationalTraceStage.InvocationStopped,
                new OperationalDecision("Invocation", "Stopped", "OTHER"));
            throw;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Agent contract {Contract} attempt {Attempt} rejected in {Phase}: {Code}")]
    private partial void LogRejected(string contract, int attempt, string phase, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Repair validation attempt {Attempt}: category {Category}; will retry {WillRetry}")]
    private partial void LogRepairRejection(int attempt, string category, bool willRetry);
}
