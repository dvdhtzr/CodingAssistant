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
    private readonly IAgentInvoker _invoker = invoker;
    private readonly OperationalTrace? _observer = observer;
    private readonly IProtectedRoundCapture? _protectedCapture = protectedCapture;
    private readonly RoleObservationCoverage? _roleCoverage = roleCoverage;

    private static readonly HashSet<ErrorCode> RetryableTransport =
        [ErrorCode.ModelOutputRejected, ErrorCode.ModelOutputTruncated, ErrorCode.ModelOutputAborted, ErrorCode.ModelThinkingOnly];

    internal bool ObservesInitialEngineer => _observer is not null;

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

        call.SourceCoordination?.RequireCall(call);
        call.LeadCoordination?.RequireCall(call);
        return await new Run<T>(this, contract, call, StartTrace(contract, call), knowledge, observeAcceptedCandidate,
            artifactObservation, acceptReceipt, cancellation).ExecuteAsync();
    }

    private AgentTraceContext? StartTrace<T>(AgentContract<T> contract, AgentCall call)
    {
        // Preserve the qualified initial SE capture scope. AO4 adds metadata-only
        // traces for other contracts under separate observation availability.
        var initialEngineer = call.Role == AgentRole.SoftwareEngineer &&
            call.Purpose == AgentPurpose.SoftwareEngineer && contract.Name == "software-engineer.implement";
        if (_observer is null || (!initialEngineer && _roleCoverage is null))
        {
            return null;
        }

        var trace = new AgentTraceContext(Guid.NewGuid().ToString("N"), 0, 0);
        if (_roleCoverage is null)
        {
            return trace;
        }

        var operation = RoleObservationCoverage.PipelineOperation(call, contract.Name);
        trace = trace with
        {
            Operation = operation,
            Path = AgentObservationPath.Pipeline,
            BatchAdjacentObservations = _invoker is AgentInvoker && (!initialEngineer || _protectedCapture is null),
            ContractMaxAttempts = contract.MaxAttempts,
            ContractMaxConsultations = contract.MaxConsultations,
            RoleContext = RoleObservationCoverage.Context(call, operation),
        };
        if (!initialEngineer)
        {
            trace.ObservationHealth.SuppressCapture();
        }

        return trace;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Agent contract {Contract} attempt {Attempt} rejected in {Phase}: {Code}")]
    private partial void LogRejected(string contract, int attempt, string phase, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Repair validation attempt {Attempt}: category {Category}; will retry {WillRetry}")]
    private partial void LogRepairRejection(int attempt, string category, bool willRetry);
}
