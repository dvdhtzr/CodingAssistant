using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace CodingAssistant.Agents.Engineering;

internal sealed record NativeEngineerRound(string LeaseId, OllamaRoundResult Result, EngineeringResult? Candidate, string? RejectionReason);

/// <summary>Unregistered, explicitly bounded initial SE round path. One MAF RunAsync and one lease per real request.</summary>
internal sealed class NativeEngineerRoundInvoker(InferenceGate gate, IModelCatalog catalog,
    INativeEngineerAuthority authority, OllamaEngineerRoundTransport transport)
{
    internal async Task RequireDigestAsync(NativeEngineerScope scope, CancellationToken cancellation)
    {
        if (await catalog.DigestAsync(scope.Model, cancellation) != scope.ModelDigest)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        cancellation.ThrowIfCancellationRequested();
    }

    internal async Task<NativeEngineerRound> InvokeAsync(NativeEngineerScope scope, string policy,
        IReadOnlyList<NativeMafMessage> history, bool streaming, bool advertiseTools, int round, int nextOrdinal,
        Func<string, (EngineeringResult? Candidate, string Reason)> evaluate, CancellationToken cancellation)
    {
        scope.Validate();
        await authority.RequireCurrentAsync(scope, cancellation);
        await using var session = await gate.BeginAsync(new InferenceRequest(scope.ProjectId, AgentRole.SoftwareEngineer,
            scope.ReferenceId, scope.SourceSha256, scope.Model), cancellation);
        // Capacity wait is not a grant: recheck after the scheduler admits the lease.
        await authority.RequireCurrentAsync(scope, cancellation);
        await RequireDigestAsync(scope, cancellation);
        var instructions = AgentRoster.Instructions(AgentRole.SoftwareEngineer) + "\n" + policy;
        using var client = new NativeMafRoundClient(transport, scope.Model, instructions, history,
            session.Lease.Id, streaming, advertiseTools);
        AIAgent agent = new ChatClientAgent(client, new ChatClientAgentOptions
        {
            Name = AgentRole.SoftwareEngineer.ToString(),
            ChatOptions = new ChatOptions { Instructions = instructions },
            UseProvidedChatClientAsIs = true,
        });
        var reply = await agent.RunAsync(history.Select(entry => entry.ToMessage()), cancellationToken: cancellation);
        var result = client.Result ?? throw new DomainException(ErrorCode.InvalidState);
        await RequireDigestAsync(scope, cancellation);
        await authority.RequireCurrentAsync(scope, cancellation);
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
                await session.CompleteAsync();
            }
        }

        // Disposal releases the scheduler slot before a tool lookup or continuation.
        return new NativeEngineerRound(session.Lease.Id, result, candidate, rejection);
    }
}
