using CodingAssistant.Application.Agents;
using CodingAssistant.Domain;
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
    public sealed record Retry(string Correction) : AgentVerdict<T>;

    /// <summary>
    /// The model asked the host for read-only information; continue with this host result appended. A
    /// consultation does not use a correction attempt but is capped by <see cref="AgentContract{T}.MaxConsultations"/>.
    /// </summary>
    public sealed record Consult(string HostResult) : AgentVerdict<T>;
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
public sealed partial class AgentPipeline(IAgentInvoker invoker, ILogger<AgentPipeline> logger)
{
    private static readonly HashSet<ErrorCode> RetryableTransport =
        [ErrorCode.ModelOutputRejected, ErrorCode.ModelOutputTruncated, ErrorCode.ModelThinkingOnly];

    public async Task<T> RunAsync<T>(AgentContract<T> contract, AgentCall call, CancellationToken cancellation)
    {
        var messages = call.Messages.ToList();
        var consultations = 0;
        for (var attempt = 1; attempt <= contract.MaxAttempts; attempt++)
        {
            string text;
            try
            {
                text = await invoker.InvokeAsync(call with { Messages = [.. messages] }, cancellation);
            }
            catch (DomainException rejected) when (RetryableTransport.Contains(rejected.Error))
            {
                LogRejected(contract.Name, attempt, "transport", rejected.Error.Code);
                var recovery = await contract.OnTransportRejection(rejected.Error, attempt);
                if (recovery is null || attempt == contract.MaxAttempts)
                {
                    throw;
                }

                messages.Add(new AgentMessage(AgentSpeaker.User, recovery));
                continue;
            }

            switch (await contract.Evaluate(text, attempt))
            {
                case AgentVerdict<T>.Accept accepted:
                    return accepted.Value;
                case AgentVerdict<T>.Retry retry:
                    LogRejected(contract.Name, attempt, "validation", ErrorCode.ModelOutputRejected.Code);
                    messages.Add(new AgentMessage(AgentSpeaker.User, retry.Correction));
                    break;
                case AgentVerdict<T>.Consult consult:
                    if (++consultations > contract.MaxConsultations)
                    {
                        throw new DomainException(ErrorCode.AtlasToolLimit);
                    }

                    messages.Add(new AgentMessage(AgentSpeaker.User, consult.HostResult));
                    attempt--; // A consultation is not a failed attempt.
                    break;
            }
        }

        throw new DomainException(ErrorCode.ModelOutputRejected);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Agent contract {Contract} attempt {Attempt} rejected in {Phase}: {Code}")]
    private partial void LogRejected(string contract, int attempt, string phase, string code);
}
