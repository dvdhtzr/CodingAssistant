using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;

namespace CodingAssistant.Agents;

public sealed partial class AgentPipeline
{
    /// <summary>One run of one contract: the conversation so far, its trace, and the attempts and consultations used.</summary>
    private sealed class Run<T>(AgentPipeline pipeline, AgentContract<T> contract, AgentCall call, AgentTraceContext? trace,
        RoleKnowledgeInvocation? knowledge, Action<ObservedAcceptedTransport>? observeAcceptedCandidate,
        OrdinaryArtifactObservation? artifactObservation, Action<AcceptedAgentReply>? acceptReceipt, CancellationToken cancellation)
    {
        private readonly OperationalTrace? _observer = pipeline._observer;
        private readonly List<AgentMessage> _messages = [.. call.Messages];
        private AgentTraceContext? _trace = trace;
        private AgentContextManifest? _manifest = trace is null ? null : call.ContextManifest;
        private int _consultations;

        public async Task<T> ExecuteAsync()
        {
            if (contract.MaxAttempts < 1)
            {
                await RecordAsync(OperationalTraceStage.InvocationStarted);
            }

            try
            {
                for (var attempt = 1; attempt <= contract.MaxAttempts; attempt++)
                {
                    var outcome = await RoundAsync(attempt);
                    if (outcome.Accepted is { } accepted)
                    {
                        return accepted.Value;
                    }

                    if (outcome.Consulted)
                    {
                        attempt--; // A consultation is not a failed attempt.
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
                    new OperationalDecision("Invocation", "Stopped", pipeline._roleCoverage is not null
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

        private async Task<RoundOutcome> RoundAsync(int attempt)
        {
            if (_trace is not null)
            {
                _trace = _trace with { Round = _trace.Round + 1, Attempt = attempt };
            }

            using var timing = Ao4PerformanceDiagnostics.Start("invocation.round");
            var round = new Round();
            round.Call = call with
            {
                Messages = [.. _messages],
                Trace = _trace,
                ContextManifest = _manifest,
                ObserveAcceptedTransport = pipeline._roleCoverage is not null && observeAcceptedCandidate is not null
                    ? value => round.Observed = value : null,
                ObserveOrdinaryLease = _trace?.Operation is not null && artifactObservation is not null
                    ? value => round.Ordinary = value : null,
            };
            await RecordRoundStartAsync(round.Call);
            try
            {
                (round.Text, round.Receipt) = await InvokeAsync(round.Call);
                await RecordAsync(OperationalTraceStage.TransportReturned);
            }
            catch (DomainException rejected) when (RetryableTransport.Contains(rejected.Error))
            {
                if (!await CorrectTransportAsync(rejected.Error, attempt))
                {
                    throw;
                }

                return new(null, false);
            }

            var evaluation = contract.Evaluate(round.Text, attempt);
            if (!evaluation.IsCompleted)
            {
                await FlushAsync();
            }

            switch (await evaluation)
            {
                case AgentVerdict<T>.Accept accepted:
                    await AcceptAsync(round);
                    return new(accepted, false);
                case AgentVerdict<T>.Retry retry:
                    await RejectAsync(retry, attempt);
                    return new(null, false);
                case AgentVerdict<T>.Consult consult:
                    await ConsultAsync(consult, round);
                    return new(null, true);
                default:
                    return new(null, false);
            }
        }

        private async Task<(string Text, AcceptedAgentReply? Receipt)> InvokeAsync(AgentCall round)
        {
            AcceptedAgentReply receipt;
            if (round.LeadCoordination is { } lead)
            {
                lead.RequireCall(round);
                await lead.RequireCurrentAsync(cancellation);
                receipt = await BoundInvoker().InvokeBoundAsync(round, lead.Round.Binding.ModelDigest, cancellation,
                    lead.RequireCurrentAsync);
            }
            else if (round.SourceCoordination is { } source)
            {
                source.RequireCall(round);
                await source.RequireCurrentAsync(cancellation);
                receipt = await BoundInvoker().InvokeBoundAsync(round, source.Round.Authority.ModelDigest, cancellation,
                    source.RequireCurrentAsync);
            }
            else if (round.Coordination is { } coordination)
            {
                await coordination.RequireCurrentAsync(cancellation);
                receipt = await BoundInvoker().InvokeBoundAsync(round, coordination.Input.ModelDigest, cancellation,
                    round.RequireCurrentAsync);
            }
            else if (knowledge is not null)
            {
                receipt = await BoundInvoker().InvokeBoundAsync(round, knowledge.Context.Scope.ModelDigest, cancellation,
                    round.RequireCurrentAsync);
            }
            else if (acceptReceipt is not null)
            {
                // The caller publishes against the exact lease, so every attempt is pinned to its model.
                receipt = await BoundInvoker().InvokeBoundAsync(round,
                    round.ExpectedModelDigest ?? throw new DomainException(ErrorCode.InvalidInput), cancellation,
                    round.RequireCurrentAsync);
            }
            else
            {
                return (await pipeline._invoker.InvokeAsync(round, cancellation), null);
            }

            return (receipt.Text, receipt);
        }

        private IReceiptBoundAgentInvoker BoundInvoker() =>
            pipeline._invoker as IReceiptBoundAgentInvoker ?? throw new DomainException(ErrorCode.InvalidState);

        /// <summary>Asks again after an unusable transport reply. False means the run must stop with that error.</summary>
        private async Task<bool> CorrectTransportAsync(ErrorCode error, int attempt)
        {
            await RecordDecisionAsync(OperationalTraceStage.TransportRejected,
                OperationalDecision.Transport(error, attempt == contract.MaxAttempts ? false : null));
            pipeline.LogRejected(contract.Name, attempt, "transport", error.Code);
            var recovery = await contract.OnTransportRejection(error, attempt);
            if (recovery is null || attempt == contract.MaxAttempts)
            {
                return false;
            }

            Append(recovery, "TransportCorrection");
            await RecordDecisionAsync(OperationalTraceStage.CorrectionAppended,
                new OperationalDecision("Transport", "CorrectionAppended", WillRetry: true));
            return true;
        }

        private async Task AcceptAsync(Round round)
        {
            if (round.Call.LeadCoordination is { } lead)
            {
                await lead.RequireCurrentAsync(cancellation);
                await lead.AcceptAsync(round.RequireReceipt(ErrorCode.DelegationNotAuthorized), cancellation);
            }

            if (round.Call.SourceCoordination is { } source)
            {
                await source.RequireCurrentAsync(cancellation);
                source.Accept(round.RequireReceipt(ErrorCode.DelegationNotAuthorized));
            }

            if (round.Call.Coordination is { } coordination)
            {
                await coordination.RequireCurrentAsync(cancellation);
                coordination.Accept(round.RequireReceipt(ErrorCode.DelegationNotAuthorized));
            }

            if (knowledge is not null)
            {
                await FlushAsync();
                await knowledge.RequireCurrentAsync(cancellation);
                knowledge.Accept(round.RequireReceipt(ErrorCode.InvalidState));
            }

            acceptReceipt?.Invoke(round.RequireReceipt(ErrorCode.InvalidState));
            await RecordDecisionAsync(OperationalTraceStage.CandidateAccepted, new OperationalDecision("Validation", "Accepted"));
            ReportAccepted(round);
        }

        private void ReportAccepted(Round round)
        {
            if (round.Observed is not null && observeAcceptedCandidate is not null)
            {
                try
                {
                    observeAcceptedCandidate(round.Observed);
                }
                catch (Exception)
                {
                    // Metadata collection is optional and not contract authority.
                }
            }

            if (round.Ordinary is not null && _trace is { Operation: not null } && !_trace.ObservationHealth.WritesSuppressed)
            {
                artifactObservation?.Accept(call, _trace, round.Ordinary);
            }
        }

        private async Task RejectAsync(AgentVerdict<T>.Retry retry, int attempt)
        {
            pipeline.LogRejected(contract.Name, attempt, "validation", ErrorCode.ModelOutputRejected.Code);
            var willRetry = attempt < contract.MaxAttempts;
            var rejection = OperationalDecision.Rejected("Validation", retry.RejectionCategory, willRetry);
            if (contract.Name == "software-engineer.repair")
            {
                pipeline.LogRepairRejection(attempt, rejection.Category ?? "UNCLASSIFIED", willRetry);
            }

            if (!willRetry)
            {
                await RecordDecisionAsync(OperationalTraceStage.ValidationRejected, rejection);
                return;
            }

            Append(retry.Correction, "ContractCorrection");
            if (_trace is not null && _observer is not null)
            {
                await _observer.RecordValidationCorrectionAsync(call, _trace, rejection);
            }
        }

        private async Task ConsultAsync(AgentVerdict<T>.Consult consult, Round round)
        {
            if (++_consultations > contract.MaxConsultations)
            {
                throw new DomainException(ErrorCode.AtlasToolLimit);
            }

            Append(consult.HostResult, "AtlasConsultation");
            await RecordDecisionAsync(OperationalTraceStage.ConsultationAppended,
                OperationalDecision.Consulted(consult.Inspection, _consultations, contract.MaxConsultations));
            await CaptureConsultationAsync(consult, round);
        }

        private async Task CaptureConsultationAsync(AgentVerdict<T>.Consult consult, Round round)
        {
            if (pipeline._protectedCapture is not { } capture || _trace is null ||
                _trace.ObservationHealth.CaptureForRound(_trace.Round) is not { } captured ||
                consult.Inspection is not { } inspection || consult.ActualResultJson is not { } resultJson)
            {
                return;
            }

            try
            {
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                budget.CancelAfter(TimeSpan.FromSeconds(1));
                if (!await capture.RecordConsultationAsync(round.Call, captured.LeaseId, captured.Policy,
                    _consultations, inspection, round.Text, resultJson, budget.Token))
                {
                    _trace.ObservationHealth.SuppressCapture();
                }
            }
            catch (Exception)
            {
                _trace.ObservationHealth.SuppressCapture();
            }
        }

        private void Append(string message, string category)
        {
            _messages.Add(new AgentMessage(AgentSpeaker.User, message));
            if (_manifest is not null)
            {
                _manifest = _manifest with { Categories = [.. _manifest.Categories, category] };
            }

            if (_trace?.RoleContext is { } categories)
            {
                _trace = _trace with { RoleContext = [.. categories, category] };
            }
        }

        private Task RecordRoundStartAsync(AgentCall round) => (_trace, _observer) switch
        {
            (null, _) or (_, null) => Task.CompletedTask,
            ({ Round: 1 }, _) => _observer.RecordInitialRoundAsync(call, round, _trace),
            _ => _observer.RecordAsync(round, _trace, OperationalTraceStage.RoundStarted),
        };

        private Task RecordAsync(OperationalTraceStage stage) =>
            _trace is null || _observer is null ? Task.CompletedTask : _observer.RecordAsync(call, _trace, stage);

        private Task RecordDecisionAsync(OperationalTraceStage stage, OperationalDecision decision) =>
            _trace is null || _observer is null ? Task.CompletedTask : _observer.RecordDecisionAsync(call, _trace, stage, decision);

        private Task FlushAsync() =>
            _trace is null || _observer is null ? Task.CompletedTask : _observer.FlushAsync(call, _trace);

        /// <summary>What one round produced. A null <see cref="Accepted"/> means the run continues.</summary>
        private readonly record struct RoundOutcome(AgentVerdict<T>.Accept? Accepted, bool Consulted);

        private sealed class Round
        {
            public AgentCall Call { get; set; } = null!;

            public string Text { get; set; } = "";

            public AcceptedAgentReply? Receipt { get; set; }

            public ObservedAcceptedTransport? Observed { get; set; }

            public ObservedOrdinaryLease? Ordinary { get; set; }

            public AcceptedAgentReply RequireReceipt(ErrorCode missing) => Receipt ?? throw new DomainException(missing);
        }
    }
}
