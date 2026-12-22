using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;

namespace CodingAssistant.Application.Collaboration;

/// <summary>Host-owned input for one decision round. The durable orchestration store must establish all bindings
/// before invocation and recheck them at publication. No owner or model can supply this as an HTTP payload.</summary>
public sealed record TechnicalLeadCommunicationRequest(string SessionId, int SessionRevision, CommunicationContext Context,
    string Model, string ModelDigest, string EvidenceJson)
{
    /// <summary>The steps the host may take itself, safest first. Recomputed at publication.</summary>
    public IReadOnlyList<HostStep> HostSteps { get; init; } = [];

    /// <summary>Set when the evidence allows exactly one step, so asking the model would add nothing.</summary>
    public HostStep? OnlyStep { get; init; }

    /// <summary>Roles whose review of the exact current source is finished. Recomputed at publication.</summary>
    public IReadOnlyList<AgentRole> FinishedReviews { get; init; } = [];

    // The job supplies this guard; it is never included in prompt data.
    public Func<CancellationToken, Task>? RequireCurrentAsync { get; init; }
}

public interface ITechnicalLeadCommunication
{
    Task<CommunicationSubmission> ProposeAsync(TechnicalLeadCommunicationRequest request, CancellationToken cancellation);
}
