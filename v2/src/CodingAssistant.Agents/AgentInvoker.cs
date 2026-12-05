using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace CodingAssistant.Agents;

/// <summary>
/// Runs one agent call as a Microsoft Agent Framework <see cref="ChatClientAgent"/> (ADR V2-001 §6.6):
/// admission through the <see cref="InferenceGate"/> (capacity, durable lease, activity), the role's
/// identity plus the call's policy as instructions, and no tools. The lease is completed when the
/// transport returns a usable answer; validating that answer is the caller's job.
/// </summary>
public sealed class AgentInvoker(InferenceGate gate, IChatClientFactory clients, IModelCatalog catalog,
    OperationalTrace? observer = null, IProtectedRoundCapture? protectedCapture = null) : IAgentInvoker
{
    public async Task<string> InvokeAsync(AgentCall call, CancellationToken cancellation)
    {
        AgentCapabilities.Require(call.Role, AgentCapability.SendMessage);
        await using var session = await gate.BeginAsync(
            new InferenceRequest(call.ProjectId, call.Role, call.ReferenceId, call.SourceSha256, call.Model), cancellation);

        if (observer is not null && call.Trace is { } trace)
        {
            await observer.RecordAsync(call, trace, OperationalTraceStage.LeaseLinked, session.Lease.Id);
        }

        using var client = clients.Create(call.Model, call.Purpose);
        if (observer is not null && call.Trace is { } providerTrace && client is OllamaChatClient ollama)
        {
            ollama.ObserveRound = metadata => observer.RecordProviderAsync(call, providerTrace, session.Lease.Id, metadata);
            if (protectedCapture is not null && !providerTrace.ObservationHealth.CaptureSuppressed)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    timeout.CancelAfter(TimeSpan.FromSeconds(1));
                    var policy = await protectedCapture.BeginAsync(call, session.Lease.Id, timeout.Token);
                    if (policy is null || !providerTrace.ObservationHealth.MatchCapturePolicy(policy, providerTrace.Round))
                    {
                        providerTrace.ObservationHealth.SuppressCapture();
                    }
                    else
                    {
                        ollama.ObserveProtectedRound = async (requestBody, responseBody, answer) =>
                        {
                            try
                            {
                                using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                                budget.CancelAfter(TimeSpan.FromSeconds(1));
                                if (!await protectedCapture.RecordAsync(call, session.Lease.Id, policy,
                                    requestBody, responseBody, answer, budget.Token))
                                {
                                    providerTrace.ObservationHealth.SuppressCapture();
                                }
                                else
                                {
                                    providerTrace.ObservationHealth.MarkCapturedRound(providerTrace.Round, session.Lease.Id, policy);
                                }
                            }
                            catch (Exception)
                            {
                                providerTrace.ObservationHealth.SuppressCapture();
                            }
                        };
                    }
                }
                catch (Exception)
                {
                    providerTrace.ObservationHealth.SuppressCapture();
                }
            }
        }

        var identity = AgentRoster.Get(call.Role);
        AIAgent agent = new ChatClientAgent(client,
            instructions: AgentRoster.Instructions(call.Role) + "\n" + call.Policy,
            name: call.Role.ToString(),
            description: identity.Goal);
        var messages = call.Messages.Select(m =>
            new ChatMessage(m.Speaker == AgentSpeaker.User ? ChatRole.User : ChatRole.Assistant, m.Text));

        // Source writes and independent Lead reviews require an observed model digest and response hash.
        var observe = call.Purpose is AgentPurpose.SoftwareEngineer or AgentPurpose.LeadSoftwareEngineer or AgentPurpose.QaEngineer;
        var before = observe ? await catalog.DigestAsync(call.Model, cancellation) : null;
        var reply = await agent.RunAsync(messages, cancellationToken: cancellation);
        if (string.IsNullOrWhiteSpace(reply.Text))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        var after = observe ? await catalog.DigestAsync(call.Model, cancellation) : null;
        cancellation.ThrowIfCancellationRequested();
        await session.CompleteAsync(observe
            ? new ResponseObservation(before, after, Domain.Primitives.Sha256Hex.Of(reply.Text).Value)
            : null);
        return reply.Text;
    }
}
