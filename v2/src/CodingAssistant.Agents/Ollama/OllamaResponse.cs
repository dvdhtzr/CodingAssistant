using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Domain;

namespace CodingAssistant.Agents.Ollama;

/// <summary>
/// Reads the final assistant answer from an Ollama <c>/api/chat</c> response (ported from v1
/// <c>LocalMafChatClient</c>). Model "thinking" is never used as an answer, and a response cut off
/// by the generation limit is rejected rather than saved partially.
/// </summary>
public static class OllamaResponse
{
    private const string ThinkOpen = "<think>";
    private const string ThinkClose = "</think>";

    public static string ReadAssistantContent(string payload, AgentPurpose purpose)
    {
        using var decoded = JsonDocument.Parse(payload);
        var response = decoded.RootElement;
        if (response.ValueKind != JsonValueKind.Object)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        if (purpose is AgentPurpose.McpFixtureSelection or AgentPurpose.McpFixtureContinuation)
        {
            _ = Domain.Primitives.CanonicalJson.Canonicalize(response);
        }

        var longForm = IsLongForm(purpose);
        if (longForm && response.TryGetProperty("done_reason", out var reason) &&
            reason.ValueKind == JsonValueKind.String && reason.GetString() == "length")
        {
            throw new DomainException(ErrorCode.ModelOutputTruncated);
        }

        if (!response.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        if (purpose is AgentPurpose.CausalEvidenceSelection or AgentPurpose.McpFixtureSelection or AgentPurpose.McpFixtureContinuation &&
            (!response.TryGetProperty("done", out var done) || done.ValueKind != JsonValueKind.True ||
                !response.TryGetProperty("done_reason", out var completed) || completed.ValueKind != JsonValueKind.String ||
                completed.GetString() != "stop" || message.TryGetProperty("tool_calls", out _)))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        if (purpose is AgentPurpose.McpFixtureSelection or AgentPurpose.McpFixtureContinuation &&
            (!message.TryGetProperty("role", out var role) || role.ValueKind != JsonValueKind.String ||
                role.GetString() != "assistant"))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        var finalText = content.GetString() ?? "";
        if (string.IsNullOrWhiteSpace(finalText))
        {
            var hasThinking = message.TryGetProperty("thinking", out var thinking) &&
                thinking.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(thinking.GetString());
            throw new DomainException(hasThinking ? ErrorCode.ModelThinkingOnly : ErrorCode.ModelOutputRejected);
        }

        if (purpose is AgentPurpose.CausalEvidenceSelection or AgentPurpose.McpFixtureSelection or AgentPurpose.McpFixtureContinuation)
        {
            // Keep the exact answer for the independent assignment-bound parser.
            return finalText;
        }

        // Engineering answers are JSON, and real source can contain a literal "<think>" string, so a
        // JSON-looking answer is never treated as hidden reasoning.
        if (purpose is AgentPurpose.SoftwareEngineer or AgentPurpose.LeadSoftwareEngineer or AgentPurpose.QaEngineer or AgentPurpose.BehavioralContractReview &&
            finalText.TrimStart().StartsWith('{'))
        {
            return finalText.Trim();
        }

        return longForm ? StripClosedThinkingPrefix(finalText) : finalText;
    }

    /// <summary>
    /// Some local Qwen templates put a complete <c>&lt;think&gt;…&lt;/think&gt;</c> block before the answer
    /// even with thinking disabled. Only the text after one properly closed leading block is used.
    /// Open-only, nested, non-leading or repeated tags are rejected.
    /// </summary>
    public static string StripClosedThinkingPrefix(string text)
    {
        var value = text.Trim();
        var opening = value.IndexOf(ThinkOpen, StringComparison.OrdinalIgnoreCase);
        var closing = value.IndexOf(ThinkClose, StringComparison.OrdinalIgnoreCase);
        if (opening < 0 && closing < 0)
        {
            return value;
        }

        if (closing < 0 || (opening >= 0 && (opening != 0 || closing <= opening + ThinkOpen.Length)) ||
            (opening == 0 && value[..closing].IndexOf(ThinkOpen, ThinkOpen.Length, StringComparison.OrdinalIgnoreCase) >= 0))
        {
            throw new DomainException(ErrorCode.ModelThinkingOnly);
        }

        var answer = value[(closing + ThinkClose.Length)..].Trim();
        return answer.Length == 0 || answer.Contains(ThinkOpen, StringComparison.OrdinalIgnoreCase) ||
            answer.Contains(ThinkClose, StringComparison.OrdinalIgnoreCase)
            ? throw new DomainException(ErrorCode.ModelThinkingOnly)
            : answer;
    }

    /// <summary>Response metadata for diagnostics only: never content, reasoning or prompts.</summary>
    public static string SafeCompletionSummary(string payload)
    {
        try
        {
            using var decoded = JsonDocument.Parse(payload);
            var root = decoded.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return "non-object-json-response";
            }

            var done = root.TryGetProperty("done_reason", out var reason) && reason.ValueKind == JsonValueKind.String
                ? OllamaCompletionMetadata.SafeReason(reason.GetString())
                : "missing";
            var prompt = root.TryGetProperty("prompt_eval_count", out var p) && p.ValueKind == JsonValueKind.Number &&
                p.TryGetInt32(out var pc) ? pc : 0;
            var generated = root.TryGetProperty("eval_count", out var e) && e.ValueKind == JsonValueKind.Number &&
                e.TryGetInt32(out var ec) ? ec : 0;
            var chars = 0;
            var hasThinking = false;
            if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
            {
                chars = message.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
                    ? c.GetString()?.Length ?? 0
                    : 0;
                hasThinking = message.TryGetProperty("thinking", out var t) && t.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(t.GetString());
            }

            return $"done_reason={done}, content_chars={chars}, has_thinking={hasThinking.ToString().ToLowerInvariant()}, " +
                $"prompt_tokens={prompt}, generated_tokens={generated}";
        }
        catch (JsonException)
        {
            return "invalid-json-response";
        }
    }

    private static bool IsLongForm(AgentPurpose purpose) =>
        purpose is AgentPurpose.Specification or AgentPurpose.SoftwareEngineer or
            AgentPurpose.LeadSoftwareEngineer or AgentPurpose.QaEngineer or AgentPurpose.BehavioralContractReview or
            AgentPurpose.CausalEvidenceSelection;
}
