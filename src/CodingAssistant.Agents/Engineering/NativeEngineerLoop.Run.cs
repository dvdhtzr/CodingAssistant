using System.Text;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;

namespace CodingAssistant.Agents.Engineering;

internal sealed partial class NativeEngineerLoop
{
    /// <summary>One generation: the typed conversation, and the rounds, attempts and lookups used so far.</summary>
    private sealed class Run
    {
        private const int MaxRounds = 5;
        private const int MaxLookups = 2;
        private const int MaxLookupBytes = 16 * 1024;
        private const int MaxAllLookupBytes = 32 * 1024;

        private readonly NativeEngineerLoop _loop;
        private readonly SoftwareEngineerRequest _request;
        private readonly NativeEngineerScope _scope;
        private readonly CoordinationSourceInvocation? _coordination;
        private readonly bool _nativeMode;
        private readonly bool _rootEntryRequired;
        private readonly string _policy;
        private readonly AgentCall _baseCall;
        private readonly CancellationToken _cancellation;
        private readonly List<NativeMafMessage> _history;
        private readonly HashSet<(string Name, string Argument)> _lookups = [];
        private AgentTraceContext _trace;
        private AgentCall? _currentCall;
        private int _attempt = 1;
        private int _resultBytes;
        private int _legacyConsultations;

        public Run(NativeEngineerLoop loop, SoftwareEngineerRequest request, NativeEngineerScope scope, bool nativeMode,
            CancellationToken cancellation)
        {
            _loop = loop;
            _request = request;
            _scope = scope;
            _coordination = request.Coordination;
            _nativeMode = nativeMode;
            _cancellation = cancellation;
            _rootEntryRequired = request.Plan.Outline.Tasks[0].Id == request.WorkItem.Id;
            var messages = SoftwareEngineerAgent.Messages(request, loop._observer is not null, out var manifest);
            _history = [.. messages.Select(message => new NativeMafMessage(new OllamaEngineerWireMessage(
                message.Speaker == AgentSpeaker.User ? "user" : "assistant", message.Text)))];
            _policy = SoftwareEngineerContracts.Policy + (nativeMode ? "\n" + NativePolicy
                : request.ExistingFiles.Count > 0 ? "\n" + SoftwareEngineerContracts.AtlasInspectionPolicy : "");
            _trace = new AgentTraceContext(scope.InvocationId, 0, 0);
            _baseCall = new AgentCall(scope.ProjectId, AgentRole.SoftwareEngineer, AgentPurpose.SoftwareEngineer,
                scope.Model, scope.ReferenceId, scope.SourceSha256, _policy, messages)
            {
                WorkBinding = request.WorkBinding,
                ContextManifest = manifest,
            };
        }

        public async Task<EngineeringResult> ExecuteAsync()
        {
            for (var round = 1; round <= MaxRounds; round++)
            {
                if (await RoundAsync(round) is { } accepted)
                {
                    return accepted;
                }
            }

            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        public Task ObserveAsync(OperationalTraceStage stage, OperationalDecision? decision = null) =>
            _loop._observer is not { } observer || _currentCall is null ? Task.CompletedTask
                : decision is null ? observer.RecordAsync(_currentCall, _trace, stage)
                : observer.RecordDecisionAsync(_currentCall, _trace, stage, decision);

        /// <summary>Runs one round. Null means the run continues.</summary>
        private async Task<EngineeringResult?> RoundAsync(int round)
        {
            _cancellation.ThrowIfCancellationRequested();
            var call = await StartRoundAsync(round);
            var advertise = _nativeMode && _request.ExistingFiles.Count > 0 && _lookups.Count < MaxLookups && round < MaxRounds;
            NativeEngineerRound received;
            try
            {
                received = await _loop._rounds.InvokeAsync(_scope, _policy, _history, advertise, round, _lookups.Count + 1,
                    ReadCandidate, _cancellation, call, _coordination);
            }
            catch (DomainException rejected) when (!_nativeMode && (rejected.Error == ErrorCode.ModelOutputRejected ||
                rejected.Error == ErrorCode.ModelOutputTruncated || rejected.Error == ErrorCode.ModelOutputAborted ||
                rejected.Error == ErrorCode.ModelThinkingOnly))
            {
                if (!await CorrectTransportAsync(rejected.Error))
                {
                    throw;
                }

                return null;
            }

            if (received.Result.ToolCall is { } lookup)
            {
                await LookUpAsync(call, received, lookup, advertise, round);
                return null;
            }

            var reason = received.RejectionReason;
            if (!_nativeMode && reason == "" && received.Candidate is null)
            {
                reason = await ConsultLegacyAsync(call, received);
                if (reason is null)
                {
                    return null;
                }
            }

            if (received.Candidate is { } accepted)
            {
                await AcceptAsync(received, accepted);
                return accepted;
            }

            // Only invalid final candidates consume correction attempts. A malformed or denied
            // native transport/tool request stops rather than being retried as a tool.
            await CorrectCandidateAsync(reason ?? throw OllamaNativeRound.Rejected());
            return null;
        }

        private async Task<AgentCall> StartRoundAsync(int round)
        {
            _trace = _trace with { Round = round, Attempt = _attempt };
            _currentCall = _baseCall with
            {
                Trace = _trace,
                TypedHistoryMessageCount = _history.Count,
                ContextManifest = round == 1 ? _baseCall.ContextManifest : null,
            };
            if (_loop._observer is { } observer)
            {
                if (round == 1)
                {
                    await observer.RecordInitialRoundAsync(_baseCall, _currentCall, _trace);
                }
                else
                {
                    await observer.RecordAsync(_currentCall, _trace, OperationalTraceStage.RoundStarted);
                }
            }

            return _currentCall;
        }

        private (EngineeringResult? Candidate, string Reason) ReadCandidate(string text)
        {
            if (!_nativeMode && _request.ExistingFiles.Count > 0 && _loop._legacyInspector.IsRequest(text))
            {
                return (null, "");
            }

            SoftwareEngineerAgent.TryCandidate(_request, text, _rootEntryRequired, out var candidate, out var reason);
            return (candidate, reason);
        }

        /// <summary>Asks again after an unusable transport reply. False means the attempts are used up.</summary>
        private async Task<bool> CorrectTransportAsync(ErrorCode error)
        {
            await ObserveAsync(OperationalTraceStage.TransportRejected, OperationalDecision.Transport(error,
                _attempt == SoftwareEngineerAgent.MaxAttempts ? false : null));
            var reason = SoftwareEngineerContracts.TransportReason(error);
            await _request.OnOutputRejected(_attempt, SoftwareEngineerContracts.Category(reason));
            if (_attempt++ == SoftwareEngineerAgent.MaxAttempts)
            {
                return false;
            }

            AppendUser(SoftwareEngineerContracts.Correction(reason));
            await ObserveAsync(OperationalTraceStage.CorrectionAppended,
                new OperationalDecision("Transport", "CorrectionAppended", WillRetry: true));
            return true;
        }

        private async Task CorrectCandidateAsync(string reason)
        {
            var category = SoftwareEngineerContracts.Category(reason);
            await _request.OnOutputRejected(_attempt, category);
            await ObserveAsync(OperationalTraceStage.ValidationRejected,
                OperationalDecision.Rejected("Validation", category, _attempt < SoftwareEngineerAgent.MaxAttempts));
            if (_attempt++ == SoftwareEngineerAgent.MaxAttempts)
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            AppendUser(SoftwareEngineerContracts.Correction(reason));
            await ObserveAsync(OperationalTraceStage.CorrectionAppended,
                new OperationalDecision("Validation", "CorrectionAppended", WillRetry: true));
        }

        private async Task LookUpAsync(AgentCall call, NativeEngineerRound received, OllamaNativeCall lookup, bool advertised, int round)
        {
            if (!advertised || !_lookups.Add((lookup.Name, lookup.Argument)))
            {
                throw new DomainException(ErrorCode.AtlasToolLimit);
            }

            var inspected = await _loop.InspectAsync(_scope, lookup, received.LeaseId, round, _lookups.Count,
                _resultBytes, _cancellation, _coordination);
            _resultBytes += Encoding.UTF8.GetByteCount(inspected.ResultJson);
            _history.Add(new NativeMafMessage(new OllamaEngineerWireMessage("assistant", "", lookup), received.LeaseId));
            _history.Add(new NativeMafMessage(
                new OllamaEngineerWireMessage("tool", inspected.ResultJson, ToolName: lookup.Name), received.LeaseId));
            await ObserveAsync(OperationalTraceStage.ConsultationAppended,
                OperationalDecision.Consulted(inspected.Observation, _lookups.Count, MaxLookups));
            await QualifiedRoundRecording.ConsultationAsync(_loop._protectedCapture, call, _scope, received.LeaseId,
                _lookups.Count, inspected, lookup, null, _cancellation);
        }

        /// <summary>Answers a lookup written as JSON text. Returns why the request was invalid, or null once it is answered.</summary>
        private async Task<string?> ConsultLegacyAsync(AgentCall call, NativeEngineerRound received)
        {
            if (_legacyConsultations >= MaxLookups)
            {
                throw new DomainException(ErrorCode.AtlasToolLimit);
            }

            await RequireCurrentAsync();
            using var lookup = CancellationTokenSource.CreateLinkedTokenSource(_cancellation);
            lookup.CancelAfter(_loop._lookupTimeout);
            AtlasInspectionReply? consultation = null;
            string? reason = null;
            try
            {
                consultation = _loop._legacyInspector.TryInspect(received.Result.Answer!, _scope.PlanSha256, _request.ExistingFiles);
            }
            catch (DomainException rejected) when (rejected.Error == ErrorCode.ModelOutputRejected)
            {
                reason = SoftwareEngineerContracts.TransportReason(rejected.Error);
            }

            lookup.Token.ThrowIfCancellationRequested();
            if (consultation is null)
            {
                return reason ?? throw new DomainException(ErrorCode.InvalidState);
            }

            var bytes = Encoding.UTF8.GetByteCount(consultation.ResultJson);
            if (bytes is < 1 or > MaxLookupBytes || _resultBytes + bytes > MaxAllLookupBytes)
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            await RequireCurrentAsync();
            await _request.OnAtlasInspection(consultation.Observation);
            _resultBytes += bytes;
            AppendUser(SoftwareEngineerContracts.InspectionResult(++_legacyConsultations, MaxLookups, consultation.ResultJson));
            await ObserveAsync(OperationalTraceStage.ConsultationAppended,
                OperationalDecision.Consulted(consultation.Observation, _legacyConsultations, MaxLookups));
            await QualifiedRoundRecording.ConsultationAsync(_loop._protectedCapture, call, _scope, received.LeaseId,
                _legacyConsultations, consultation, null, received.Result.Answer, _cancellation);
            return null;
        }

        private async Task AcceptAsync(NativeEngineerRound received, EngineeringResult accepted)
        {
            await RequireCurrentAsync();
            _cancellation.ThrowIfCancellationRequested();
            _coordination?.Accept(new AcceptedAgentReply(received.Result.Answer!, received.LeaseId,
                _scope.ModelDigest, accepted.ResponseSha256));
            await ObserveAsync(OperationalTraceStage.CandidateAccepted, new OperationalDecision("Validation", "Accepted"));
        }

        private async Task RequireCurrentAsync()
        {
            await _loop._rounds.RequireModeAsync(_scope, _cancellation);
            await _loop._rounds.RequireAuthorityAsync(_scope, _coordination, _cancellation);
        }

        private void AppendUser(string text) =>
            _history.Add(new NativeMafMessage(new OllamaEngineerWireMessage("user", text)));
    }
}
