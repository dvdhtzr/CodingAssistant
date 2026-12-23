using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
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
    OperationalTrace? observer = null, IProtectedRoundCapture? protectedCapture = null,
    RoleObservationCoverage? roleCoverage = null) : IAgentInvoker, IReceiptBoundAgentInvoker
{
    public async Task<string> InvokeAsync(AgentCall call, CancellationToken cancellation)
    {
        if (call.SourceCoordination is not null || call.LeadCoordination is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        using var timing = Ao4PerformanceDiagnostics.Start("invocation.ordinary");
        var result = await InvokeObservedAsync(call, call.ExpectedModelDigest, cancellation, call.RequireCurrentAsync);
        if (roleCoverage is not null && call.ObserveAcceptedTransport is { } observe &&
            Sha256Hex.IsValid(result.ModelDigest) && Sha256Hex.IsValid(result.ResponseSha256))
        {
            try
            {
                observe(new(result.LeaseId, result.ModelDigest!, result.ResponseSha256!));
            }
            catch (Exception)
            {
                // Optional observation must not alter the authoritative transport outcome.
            }
        }

        using var candidateTiming = Ao4PerformanceDiagnostics.Start("invocation.ordinary-lease-callback");
        if (roleCoverage is not null && call.ObserveOrdinaryLease is { } ordinary)
        {
            try
            {
                ordinary(new(result.LeaseId, result.ModelDigest, result.ResponseSha256));
            }
            catch (Exception)
            {
                // Optional observation never changes transport acceptance.
            }
        }

        return result.Text;
    }

    public async Task<AcceptedAgentReply> InvokeBoundAsync(AgentCall call, string expectedModelDigest, CancellationToken cancellation,
        Func<CancellationToken, Task>? requireCurrent = null)
    {
        _ = Domain.Primitives.Sha256Hex.Parse(expectedModelDigest);
        if (call.SourceCoordination is { } source)
        {
            source.RequireCall(call);
            if (expectedModelDigest != source.Round.Authority.ModelDigest)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            requireCurrent = source.RequireCurrentAsync;
        }

        if (call.LeadCoordination is { } lead)
        {
            lead.RequireCall(call);
            if (expectedModelDigest != lead.Round.Binding.ModelDigest)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            requireCurrent = lead.RequireCurrentAsync;
        }

        var result = await InvokeObservedAsync(call, expectedModelDigest, cancellation, requireCurrent);
        return new(result.Text, result.LeaseId, result.ModelDigest!, result.ResponseSha256!);
    }

    private sealed record InvocationResult(string Text, string LeaseId, string? ModelDigest, string? ResponseSha256);

    private async Task<InvocationResult> InvokeObservedAsync(AgentCall call, string? expectedModelDigest,
        CancellationToken cancellation, Func<CancellationToken, Task>? requireCurrent)
    {
        if (observer is null || roleCoverage is null || call.Trace is not null)
        {
            return await InvokeCoreAsync(call, expectedModelDigest, cancellation, requireCurrent);
        }

        // A direct call is one observed provider round, not a validated operation.
        // Do not alter AgentCall.Trace: MCP admission requires it to be null.
        var trace = new AgentTraceContext(Guid.NewGuid().ToString("N"), 1, 1)
        {
            Operation = RoleObservationCoverage.DirectOperation(call),
            Path = AgentObservationPath.DirectRound,
            BatchAdjacentObservations = true,
            RoleContext = RoleObservationCoverage.Context(call, RoleObservationCoverage.DirectOperation(call)),
        };
        trace.ObservationHealth.SuppressCapture();
        await observer.RecordInitialRoundAsync(call, call, trace);
        try
        {
            var result = await InvokeCoreAsync(call, expectedModelDigest, cancellation, requireCurrent, trace);
            await observer.RecordAsync(call, trace, OperationalTraceStage.TransportReturned);
            return result;
        }
        catch (OperationCanceledException)
        {
            await observer.RecordAsync(call, trace, OperationalTraceStage.InvocationCancelled);
            throw;
        }
        catch (DomainException stopped)
        {
            await observer.RecordDecisionAsync(call, trace, OperationalTraceStage.InvocationStopped,
                new OperationalDecision("Invocation", "Stopped", OperationalDecision.RoleStopCode(stopped.Error)));
            throw;
        }
        catch
        {
            await observer.RecordDecisionAsync(call, trace, OperationalTraceStage.InvocationStopped,
                new OperationalDecision("Invocation", "Stopped", "OTHER"));
            throw;
        }
    }

    private async Task<InvocationResult> InvokeCoreAsync(AgentCall call, string? expectedModelDigest, CancellationToken cancellation,
        Func<CancellationToken, Task>? requireCurrent = null, AgentTraceContext? directTrace = null)
    {
        using var timing = Ao4PerformanceDiagnostics.Start("invocation.core");
        RequirePurpose(call, expectedModelDigest, requireCurrent);
        var knowledge = call.KnowledgeContextSha256 is { } context
            ? KnowledgeReceipt(call, context, expectedModelDigest, requireCurrent)
            : null;
        AgentCapabilities.Require(call.Role, AgentCapability.SendMessage);
        if (call.Purpose == AgentPurpose.BehavioralContractReview && call.Role != AgentRole.QaEngineer)
        {
            throw new DomainException(ErrorCode.AgentCapabilityDenied);
        }

        var observedTrace = call.Trace ?? directTrace;
        Func<Task>? beforeQueued = observer is not null && observedTrace is { BatchAdjacentObservations: true }
            ? () => observer.FlushAsync(call, observedTrace)
            : null;
        await using var session = await gate.BeginAsync(
            new InferenceRequest(call.ProjectId, call.Role, call.ReferenceId, call.SourceSha256, call.Model)
            {
                Coordination = call.SourceCoordination?.Round,
                LeadCoordination = call.LeadCoordination?.Round,
            }, cancellation, beforeQueued);

        if (observer is not null && observedTrace is { } trace)
        {
            await observer.RecordAsync(call, trace, OperationalTraceStage.LeaseLinked, session.Lease.Id);
        }

        using var client = clients.Create(call.Model, call.Purpose);
        if (observer is not null && observedTrace is { } providerTrace && client is OllamaChatClient ollama)
        {
            ollama.ObserveRound = metadata => observer.RecordProviderAsync(call, providerTrace, session.Lease.Id, metadata);
            if (protectedCapture is not null && call.Trace is not null && !providerTrace.ObservationHealth.CaptureSuppressed)
            {
                await AttachCaptureAsync(protectedCapture, ollama, call, providerTrace, session.Lease.Id, cancellation);
            }
        }

        var (text, observation) = await AskAsync(client, call, expectedModelDigest, cancellation, requireCurrent);
        if (knowledge is not null)
        {
            await requireCurrent!(cancellation);
            await session.CompleteKnowledgeAsync(knowledge, observation!);
        }
        else
        {
            if (call.Coordination is not null || call.SourceCoordination is not null || call.LeadCoordination is not null)
            {
                await (requireCurrent ?? throw new DomainException(ErrorCode.DelegationNotAuthorized))(cancellation);
            }

            await session.CompleteAsync(observation);
        }

        return new(text, session.Lease.Id, session.Lease.ModelDigest, session.Lease.ResponseSha256);
    }

    private static void RequirePurpose(AgentCall call, string? expectedModelDigest, Func<CancellationToken, Task>? requireCurrent)
    {
        // The causal wire contract is qualified separately. No generic agent
        // entry point may dispatch it before the owner admission adapter exists.
        if (call.Purpose == AgentPurpose.CausalEvidenceSelection)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (call.Purpose is AgentPurpose.McpFixtureSelection or AgentPurpose.McpFixtureContinuation &&
            (call.Role != AgentRole.SoftwareEngineer || expectedModelDigest is null || requireCurrent is null ||
                !call.ReferenceId.StartsWith("mcp:", StringComparison.Ordinal) ||
                !Sha256Hex.IsValid(call.SourceSha256) || call.Trace is not null))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    private static KnowledgeInferenceReceipt KnowledgeReceipt(AgentCall call, string context, string? expectedModelDigest,
        Func<CancellationToken, Task>? requireCurrent)
    {
        var role = call.Purpose switch
        {
            AgentPurpose.Interview or AgentPurpose.Specification => AgentRole.ProductOwner,
            AgentPurpose.Architecture => AgentRole.SolutionArchitect,
            AgentPurpose.TechnicalLead => AgentRole.TechnicalLead,
            AgentPurpose.SoftwareEngineer => AgentRole.SoftwareEngineer,
            AgentPurpose.LeadSoftwareEngineer => AgentRole.LeadSoftwareEngineer,
            AgentPurpose.QaEngineer => AgentRole.QaEngineer,
            _ => throw new DomainException(ErrorCode.AgentCapabilityDenied),
        };
        if (call.Role != role || requireCurrent is null || !Sha256Hex.IsValid(expectedModelDigest) ||
            !Sha256Hex.IsValid(call.SourceSha256))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var receipt = new KnowledgeInferenceReceipt(role, call.ReferenceId, call.SourceSha256!, context, expectedModelDigest!);
        _ = receipt.Payload();
        return receipt;
    }

    /// <summary>Starts the owner-approved protected capture of this round. A failure stops the capture, never the call.</summary>
    private static async Task AttachCaptureAsync(IProtectedRoundCapture capture, OllamaChatClient client, AgentCall call,
        AgentTraceContext trace, string leaseId, CancellationToken cancellation)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(1));
            var policy = await capture.BeginAsync(call, leaseId, timeout.Token);
            if (policy is null || !trace.ObservationHealth.MatchCapturePolicy(policy, trace.Round))
            {
                trace.ObservationHealth.SuppressCapture();
                return;
            }

            client.ObserveProtectedRound = async (requestBody, responseBody, answer) =>
            {
                try
                {
                    using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    budget.CancelAfter(TimeSpan.FromSeconds(1));
                    if (!await capture.RecordAsync(call, leaseId, policy, requestBody, responseBody, answer, budget.Token))
                    {
                        trace.ObservationHealth.SuppressCapture();
                    }
                    else
                    {
                        trace.ObservationHealth.MarkCapturedRound(trace.Round, leaseId, policy);
                    }
                }
                catch (Exception)
                {
                    trace.ObservationHealth.SuppressCapture();
                }
            };
        }
        catch (Exception)
        {
            trace.ObservationHealth.SuppressCapture();
        }
    }

    /// <summary>Sends the call to the model and, where the caller needs proof, checks that the model did not change meanwhile.</summary>
    private async Task<(string Text, ResponseObservation? Observation)> AskAsync(IChatClient client, AgentCall call,
        string? expectedModelDigest, CancellationToken cancellation, Func<CancellationToken, Task>? requireCurrent)
    {
        AIAgent agent = new ChatClientAgent(client,
            instructions: AgentRoster.Instructions(call.Role) + "\n" + call.Policy,
            name: call.Role.ToString(),
            description: AgentRoster.Get(call.Role).Goal);
        var messages = call.Messages.Select(m =>
            new ChatMessage(m.Speaker == AgentSpeaker.User ? ChatRole.User : ChatRole.Assistant, m.Text));

        // Source writes and independent Lead reviews require an observed model digest and response hash.
        var observe = expectedModelDigest is not null ||
            call.Purpose is AgentPurpose.SoftwareEngineer or AgentPurpose.LeadSoftwareEngineer or AgentPurpose.QaEngineer or AgentPurpose.BehavioralContractReview;
        var before = observe ? await catalog.DigestAsync(call.Model, cancellation) : null;
        if (expectedModelDigest is not null && before != expectedModelDigest)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        if (requireCurrent is not null)
        {
            await requireCurrent(cancellation);
        }

        cancellation.ThrowIfCancellationRequested();
        var options = call.ResponseSchema is { } schema
            ? new ChatClientAgentRunOptions(new ChatOptions { ResponseFormat = ChatResponseFormat.ForJsonSchema(schema) })
            : null;
        var reply = await agent.RunAsync(messages, options: options, cancellationToken: cancellation);
        if (string.IsNullOrWhiteSpace(reply.Text))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        var after = observe ? await catalog.DigestAsync(call.Model, cancellation) : null;
        cancellation.ThrowIfCancellationRequested();
        if (expectedModelDigest is not null && after != expectedModelDigest)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        return (reply.Text, observe ? new ResponseObservation(before, after, Sha256Hex.Of(reply.Text).Value) : null);
    }
}
