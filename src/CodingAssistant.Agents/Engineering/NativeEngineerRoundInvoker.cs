using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace CodingAssistant.Agents.Engineering;

internal sealed record NativeEngineerRound(string LeaseId, OllamaRoundResult Result, EngineeringResult? Candidate, string? RejectionReason);

/// <summary>Unregistered, explicitly bounded initial SE round path. One MAF RunAsync and one lease per real request.</summary>
internal sealed class NativeEngineerRoundInvoker(InferenceGate gate, IEngineerProtocolAdmission admission,
    INativeEngineerAuthority authority, OllamaEngineerRoundTransport transport, LiveInferenceSnapshots? live = null,
    OperationalTrace? observer = null, IProtectedRoundCapture? protectedCapture = null)
{
    internal Task RequireModeAsync(NativeEngineerScope scope, CancellationToken cancellation) =>
        admission.RequireCurrentAsync(scope.Qualification, cancellation);

    internal async Task RequireAuthorityAsync(NativeEngineerScope scope, CoordinationSourceInvocation? coordination,
        CancellationToken cancellation)
    {
        if (coordination is null)
        {
            await authority.RequireCurrentAsync(scope, cancellation);
        }
        else
        {
            coordination.RequireNativeScope(scope);
            await authority.RequireCoordinatedAsync(scope, coordination.Round,
                await coordination.ResolvePinsAsync(cancellation), cancellation);
        }
    }

    internal async Task<NativeEngineerRound> InvokeAsync(NativeEngineerScope scope, string policy,
        IReadOnlyList<NativeMafMessage> history, bool advertiseTools, int round, int nextOrdinal,
        Func<string, (EngineeringResult? Candidate, string Reason)> evaluate, CancellationToken cancellation,
        AgentCall? observationCall = null, CoordinationSourceInvocation? coordination = null)
    {
        scope.Validate();
        await RequireAuthorityAsync(scope, coordination, cancellation);
        await using var session = await gate.BeginAsync(new InferenceRequest(scope.ProjectId, AgentRole.SoftwareEngineer,
            scope.ReferenceId, scope.SourceSha256, scope.Model)
        {
            Coordination = coordination?.Round,
        }, cancellation);
        if (observer is not null && observationCall?.Trace is { } trace)
        {
            await observer.RecordAsync(observationCall, trace, OperationalTraceStage.LeaseLinked, session.Lease.Id);
        }

        // Capacity wait is not a grant: recheck after the scheduler admits the lease.
        await RequireAuthorityAsync(scope, coordination, cancellation);
        await RequireModeAsync(scope, cancellation);
        using var observation = live?.Begin(new LiveRoundIdentity(scope.ProjectId, scope.InvocationId, session.Lease.Id,
            scope.RunId, scope.WorkItemId, round, scope.Qualification.Streaming));
        var recordingPolicy = await QualifiedRoundRecording.BeginAsync(observer is null ? null : protectedCapture,
            observationCall, session.Lease.Id, cancellation);
        var instructions = AgentRoster.Instructions(AgentRole.SoftwareEngineer) + "\n" + policy;
        using var client = new NativeMafRoundClient(transport, scope.Model, instructions, history,
            session.Lease.Id, scope.Qualification.Streaming, scope.Qualification.NativeAtlas, advertiseTools, observation,
            observer is not null && observationCall?.Trace is not null, recordingPolicy is not null);
        AIAgent agent = new ChatClientAgent(client, new ChatClientAgentOptions
        {
            Name = AgentRole.SoftwareEngineer.ToString(),
            ChatOptions = new ChatOptions { Instructions = instructions },
            UseProvidedChatClientAsIs = true,
        });
        AgentResponse reply;
        try
        {
            if (coordination is not null)
            {
                await RequireModeAsync(scope, cancellation);
                await RequireAuthorityAsync(scope, coordination, cancellation);
            }

            reply = await agent.RunAsync(history.Select(entry => entry.ToMessage()), cancellationToken: cancellation);
            if (client.Result is not null)
            {
                observation?.Finish(LiveRoundState.TransportReceived);
            }
        }
        catch (OperationCanceledException)
        {
            observation?.Finish(LiveRoundState.Cancelled);
            observationCall?.Trace?.ObservationHealth.SuppressCapture();
            throw;
        }
        catch
        {
            observationCall?.Trace?.ObservationHealth.SuppressCapture();
            throw;
        }
        finally
        {
            if (observer is not null && observationCall?.Trace is { } providerTrace && client.Metadata is { } metadata)
            {
                await observer.RecordProviderAsync(observationCall, providerTrace, session.Lease.Id, metadata);
            }
        }

        var result = client.Result ?? throw new DomainException(ErrorCode.InvalidState);
        if (observer is not null && observationCall?.Trace is { } returnedTrace)
        {
            await observer.RecordAsync(observationCall, returnedTrace, OperationalTraceStage.TransportReturned);
        }

        await RequireModeAsync(scope, cancellation);
        await RequireAuthorityAsync(scope, coordination, cancellation);
        await QualifiedRoundRecording.RecordAsync(protectedCapture, observationCall, scope, session.Lease.Id,
            recordingPolicy, client.TakePreparedRequest(), result, cancellation);
        cancellation.ThrowIfCancellationRequested();
        EngineeringResult? candidate = null;
        string? rejection = null;
        if (result.ToolCall is { } call)
        {
            var native = new NativeMafMessage(new OllamaEngineerWireMessage("assistant", "", call), session.Lease.Id);
            var messages = reply.Messages.ToArray();
            if (!string.IsNullOrEmpty(reply.Text) || messages.Length != 1 || !native.Matches(messages[0]))
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            var turn = new NativeAtlasTurn(session.Lease.Id, round, nextOrdinal, OllamaNativeToolContract.Operation(call.Name));
            await session.CompleteNativeToolAsync(scope, turn, scope.ModelDigest, scope.ModelDigest);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(result.Answer) || reply.Text != result.Answer ||
                reply.Messages.SelectMany(message => message.Contents).Any(content => content is not TextContent))
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            cancellation.ThrowIfCancellationRequested();
            (candidate, rejection) = evaluate(result.Answer);
            if (candidate is not null)
            {
                var proof = new QualifiedEngineerCandidate(scope, session.Lease.Id, round,
                    Sha256Hex.Of(result.Answer).Value, CanonicalJson.Hash(ChangeSetRules.Validate(candidate.Changes)).Value);
                if (candidate.ResponseSha256 != proof.ResponseSha256)
                {
                    throw new DomainException(ErrorCode.InvalidState);
                }

                await session.CompleteQualifiedCandidateAsync(proof);
                candidate = candidate with { QualifiedCandidate = proof };
            }
            else
            {
                // Invalid final text and legacy text consultations are not source candidates.
                if (coordination is null)
                {
                    await session.CompleteAsync();
                }
                else
                {
                    await session.CompleteCoordinatedNonCandidateAsync(scope);
                }
            }
        }

        // Disposal releases the scheduler slot before a tool lookup or continuation.
        return new NativeEngineerRound(session.Lease.Id, result, candidate, rejection);
    }
}
