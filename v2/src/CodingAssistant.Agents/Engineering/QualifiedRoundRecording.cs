using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Observatory;

namespace CodingAssistant.Agents.Engineering;

/// <summary>Optional G1 recording, with invocation-local first-round consent and bounded awaited callbacks.
/// No capture outcome can grant inference, source or tool authority.</summary>
internal static class QualifiedRoundRecording
{
    internal static async Task<RecordingPolicy?> BeginAsync(IProtectedRoundCapture? capture, AgentCall? call,
        string leaseId, CancellationToken cancellation)
    {
        if (capture is null || call?.Trace is not { } trace || trace.ObservationHealth.CaptureSuppressed)
        {
            return null;
        }

        try
        {
            using var budget = Budget(cancellation);
            var policy = await capture.BeginAsync(call, leaseId, budget.Token);
            if (policy is not null && trace.ObservationHealth.MatchCapturePolicy(policy, trace.Round))
            {
                return policy;
            }
        }
        catch (Exception)
        {
            // First-round or current consent cannot be established.
        }

        trace.ObservationHealth.SuppressCapture();
        return null;
    }

    internal static async Task RecordAsync(IProtectedRoundCapture? capture, AgentCall? call, NativeEngineerScope scope,
        string leaseId, RecordingPolicy? policy, string? body, OllamaRoundResult result, CancellationToken cancellation)
    {
        if (capture is null || call?.Trace is not { } trace || policy is null || trace.ObservationHealth.CaptureSuppressed)
        {
            return;
        }

        try
        {
            if (body is not null && !trace.ObservationHealth.WritesSuppressed)
            {
                var completion = result.Completion;
                var content = new QualifiedRoundContent(body, scope.Qualification.Streaming, result.WireBytes, result.Frames,
                    result.AnswerCharacters, result.Answer, NativeCall(result.ToolCall), completion.PromptEvalCount,
                    completion.EvalCount, completion.TotalDuration, completion.LoadDuration, completion.PromptEvalDuration, completion.EvalDuration);
                using var budget = Budget(cancellation);
                if (await capture.RecordQualifiedAsync(call, scope, leaseId, policy, content, budget.Token))
                {
                    trace.ObservationHealth.MarkCapturedRound(trace.Round, leaseId, policy);
                    return;
                }
            }
        }
        catch (Exception)
        {
            // Fail closed on storage, key, association, policy or sanitization errors.
        }

        trace.ObservationHealth.SuppressCapture();
    }

    internal static async Task ConsultationAsync(IProtectedRoundCapture? capture, AgentCall? call, NativeEngineerScope scope,
        string leaseId, int ordinal, AtlasInspectionReply inspected, OllamaNativeCall? nativeCall, string? legacyRequest,
        CancellationToken cancellation)
    {
        if (capture is null || call?.Trace is not { } trace ||
            trace.ObservationHealth.CaptureForRound(trace.Round) is not { } admitted || admitted.LeaseId != leaseId)
        {
            return;
        }

        try
        {
            using var budget = Budget(cancellation);
            if (!trace.ObservationHealth.WritesSuppressed && await capture.RecordQualifiedConsultationAsync(call, scope,
                leaseId, admitted.Policy, ordinal, inspected.Observation, NativeCall(nativeCall), legacyRequest,
                inspected.ResultJson, budget.Token))
            {
                return;
            }
        }
        catch (Exception)
        {
            // No diagnostic failure changes the already-authorized consultation.
        }

        trace.ObservationHealth.SuppressCapture();
    }

    private static QualifiedNativeCall? NativeCall(OllamaNativeCall? call) =>
        call is null ? null : new QualifiedNativeCall(call.Name, call.ArgumentName, call.Argument, call.ProviderIndex);

    private static CancellationTokenSource Budget(CancellationToken cancellation)
    {
        var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        budget.CancelAfter(TimeSpan.FromSeconds(1));
        return budget;
    }
}
