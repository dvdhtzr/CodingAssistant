using CodingAssistant.Domain.Collaboration;

namespace CodingAssistant.Application.Collaboration;

/// <summary>Host-owned input for one decision round. The durable orchestration store must establish all bindings
/// before invocation and recheck them at publication. No owner or model can supply this as an HTTP payload.</summary>
public sealed record TechnicalLeadCommunicationRequest(string SessionId, int SessionRevision, CommunicationContext Context,
    string Model, string ModelDigest, string EvidenceJson)
{
    // The job supplies this guard; it is never included in prompt data.
    public Func<CancellationToken, Task>? RequireCurrentAsync { get; init; }
}

public interface ITechnicalLeadCommunication
{
    Task<CommunicationSubmission> ProposeAsync(TechnicalLeadCommunicationRequest request, CancellationToken cancellation);
}
