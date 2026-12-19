using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Discovery;

namespace CodingAssistant.Agents.ProductOwner;

/// <summary>
/// The Product Owner agent: interview turns and specification drafts (v1 <c>MafAgentTeam</c>), run
/// through the <see cref="AgentPipeline"/> with v1's retry behaviour:
/// <list type="bullet">
/// <item>Interview: a malformed or repeated question gets one correction. A second repeat becomes the
/// readiness fallback; a second malformed reply is rejected.</item>
/// <item>Draft: an empty, truncated or invalid draft gets one correction; a second failure is rejected.</item>
/// </list>
/// </summary>
public sealed class ProductOwnerAgent(AgentPipeline pipeline) : IProductOwner
{
    public Task<InterviewReply> AskAsync(ProductOwnerRequest request, CancellationToken cancellation)
    {
        var contract = new AgentContract<InterviewReply>("product-owner.interview", 2,
            (text, attempt) => Task.FromResult(EvaluateQuestion(text, attempt, request.Transcript)),
            (_, _) => Task.FromResult<string?>(null));
        return pipeline.RunAsync(contract, Call(request, AgentPurpose.Interview, ProductOwnerContracts.InterviewPolicy, []),
            cancellation, artifactObservation: request.ArtifactObservation);
    }

    public Task<string> DraftSpecificationAsync(ProductOwnerRequest request, CancellationToken cancellation)
    {
        var contract = new AgentContract<string>("product-owner.specification", 2,
            (text, attempt) => Task.FromResult(EvaluateDraft(text, attempt)),
            (error, attempt) => Task.FromResult(attempt == 1 && error != ErrorCode.ModelThinkingOnly
                ? ProductOwnerContracts.DraftCorrection
                : null));
        return pipeline.RunAsync(contract,
            Call(request, AgentPurpose.Specification, ProductOwnerContracts.SpecificationPolicy,
                [new AgentMessage(AgentSpeaker.User, ProductOwnerContracts.DraftRequest)]),
            cancellation, artifactObservation: request.ArtifactObservation);
    }

    /// <summary>
    /// Reads a Product Owner reply (v1 <c>ParseInterviewReply</c>). A plain-text question is accepted
    /// but can never claim readiness; JSON-looking, code-like or reasoning-like text is rejected.
    /// </summary>
    public static InterviewReply ParseInterviewReply(string? content)
    {
        var value = content?.Trim() ?? "";
        if (value.Length == 0)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        // Some small models wrap schema-constrained JSON in a fence.
        if (value.StartsWith("```json\n", StringComparison.OrdinalIgnoreCase) && value.EndsWith("\n```", StringComparison.Ordinal))
        {
            value = value[8..^4].Trim();
        }

        try
        {
            using var parsed = JsonDocument.Parse(value);
            var root = parsed.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("readyForSpecification", out var ready) ||
                ready.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            return new InterviewReply(InterviewText.ValidAssistantMessage(message.GetString()), ready.GetBoolean(),
                ParseChoice(root));
        }
        catch (JsonException)
        {
            if (value.Length <= 3000 && value.Contains('?') && !value.Contains('{') && !value.Contains('}') &&
                !value.Contains('`') && !value.Contains('<') && !value.Contains('>') && !value.StartsWith('[') &&
                !value.Contains("thinking", StringComparison.OrdinalIgnoreCase))
            {
                return new InterviewReply(InterviewText.ValidAssistantMessage(value), false);
            }

            throw new DomainException(ErrorCode.ModelOutputRejected);
        }
    }

    private static InterviewChoice? ParseChoice(JsonElement root)
    {
        if (!root.TryGetProperty("choice", out var proposal) || proposal.ValueKind != JsonValueKind.Object ||
            !proposal.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String ||
            !proposal.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Array ||
            options.GetArrayLength() is < 2 or > 5 || options.EnumerateArray().Any(o => o.ValueKind != JsonValueKind.String))
        {
            return null;
        }

        ChoiceKind? parsedKind = kind.GetString() switch
        {
            "single" => ChoiceKind.Single,
            "multiple" => ChoiceKind.Multiple,
            _ => null,
        };
        return parsedKind is { } k
            ? InterviewText.ValidChoice(new InterviewChoice(k, [.. options.EnumerateArray().Select(o => o.GetString() ?? "")]))
            : null;
    }

    private static AgentVerdict<InterviewReply> EvaluateQuestion(string text, int attempt,
        IReadOnlyList<InterviewMessage> transcript)
    {
        InterviewReply reply;
        try
        {
            reply = ParseInterviewReply(text);
        }
        catch (DomainException) when (attempt == 1)
        {
            return new AgentVerdict<InterviewReply>.Retry(InterviewQuestionQuality.Correction);
        }

        if (!InterviewQuestionQuality.RepeatsResolvedQuestion(reply, transcript))
        {
            return new AgentVerdict<InterviewReply>.Accept(reply);
        }

        return attempt == 1
            ? new AgentVerdict<InterviewReply>.Retry(InterviewQuestionQuality.Correction)
            : new AgentVerdict<InterviewReply>.Accept(InterviewQuestionQuality.RepetitionFallback);
    }

    private static AgentVerdict<string> EvaluateDraft(string text, int attempt)
    {
        try
        {
            return new AgentVerdict<string>.Accept(InterviewText.ValidSpecification(text));
        }
        catch (DomainException) when (attempt == 1)
        {
            return new AgentVerdict<string>.Retry(ProductOwnerContracts.DraftCorrection);
        }
    }

    internal static AgentCall Call(ProductOwnerRequest request, AgentPurpose purpose, string policy,
        IReadOnlyList<AgentMessage> trailing)
    {
        if (string.IsNullOrWhiteSpace(request.Objective) || request.Objective.Length > 4000 ||
            request.Transcript.Count > InterviewText.MaxTranscriptMessages)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        List<AgentMessage> messages =
        [
            new(AgentSpeaker.User, "PROJECT OBJECTIVE (owner-supplied):\n" + request.Objective),
            .. request.Transcript.Select(m => new AgentMessage(
                m.Speaker == InterviewSpeaker.Owner ? AgentSpeaker.User : AgentSpeaker.Assistant, m.Content)),
            .. trailing,
        ];
        var call = new AgentCall(request.ProjectId, AgentRole.ProductOwner, purpose, request.Model, request.ReferenceId, null,
            ProductOwnerContracts.WithSkill(policy, request.SkillInstructions), messages);
        return request.Coordination?.Bind(call) ?? call;
    }
}
