using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Collaboration;

/// <summary>Internal durable inbox/outbox boundary. No public write endpoint; callers must be trusted role invocations.
/// Publication must atomically recapture the exact project/run/work item/assignment and current source and policy,
/// validate the accepted role invocation, validate evidence/challenge references, check exact replay, enforce
/// conversation limits, and persist message plus metadata-only activity. Natural-language content cannot admit
/// work, close issues or authorize source writes. The accepted inference receipt is bound to the session epoch and exact raw structured reply.</summary>
public interface IAgentCommunicationStore
{
    Task<CommunicationReceipt> PublishAsync(CommunicationSubmission submission, CancellationToken cancellation);

    /// <summary>Atomically rechecks the running decision job, its current evidence and pinned lease before publication.</summary>
    Task<CommunicationReceipt> PublishDecisionAsync(JobContext job, CommunicationSubmission submission, CancellationToken cancellation);

    /// <summary>Publishes a step the host chose for the running decision job, without a model reply or lease.
    /// The step must still be one the current evidence allows, and the saved message records the reason.</summary>
    Task<CommunicationReceipt> PublishHostStepAsync(JobContext job, HostStep step, string reason, CancellationToken cancellation);

    /// <summary>Read-only, project-scoped ordered cursor, at most 200 messages. No cross-project lookup.</summary>
    Task<IReadOnlyList<CommunicationReceipt>> ListAsync(ProjectId project, long after, AgentRole? role, string direction, CancellationToken cancellation);
}
