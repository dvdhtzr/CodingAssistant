using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Agents;

/// <summary>Host-observed stages only. A candidate acceptance is not a source commit.</summary>
public enum OperationalTraceStage
{
    InvocationStarted,
    RoundStarted,
    LeaseLinked,
    ProviderObserved,
    TransportReturned,
    TransportRejected,
    ValidationRejected,
    CorrectionAppended,
    ConsultationAppended,
    CandidateAccepted,
    InvocationStopped,
    InvocationCancelled,
}

/// <summary>Optional metadata-only projection through the existing activity port.
/// Failure cannot confer authority or replace the engineering operation's outcome.
/// </summary>
public sealed partial class OperationalTrace(IActivityWriter activity, IActivityNotifier notifier,
    TimeProvider clock, ILogger<OperationalTrace> logger)
{
    public Task RecordAsync(AgentCall call, AgentTraceContext context, OperationalTraceStage stage,
        string? leaseId = null) => RecordCoreAsync(call, context, stage, leaseId, null, null);

    internal Task RecordProviderAsync(AgentCall call, AgentTraceContext context, string leaseId, OllamaRoundMetadata metadata) =>
        RecordCoreAsync(call, context, OperationalTraceStage.ProviderObserved, leaseId, metadata, null);

    internal Task RecordDecisionAsync(AgentCall call, AgentTraceContext context, OperationalTraceStage stage, OperationalDecision decision) =>
        RecordCoreAsync(call, context, stage, null, null, decision);

    private async Task RecordCoreAsync(AgentCall call, AgentTraceContext context, OperationalTraceStage stage,
        string? leaseId, OllamaRoundMetadata? provider, OperationalDecision? decision)
    {
        try
        {
            var row = CreateEvent(call, context, stage, leaseId, provider, decision);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await activity.AppendAsync(row, timeout.Token);
            await notifier.NotifyAsync(call.ProjectId, timeout.Token);
        }
        catch (Exception)
        {
            // Do not log exception contents or fail the underlying operation. Missing observations
            // remain missing; a consumer cannot infer a complete invocation from these rows alone.
            LogObservationUnavailable(context.InvocationId, stage);
        }
    }

    internal Task RecordInitialRoundAsync(AgentCall call, AgentCall roundCall, AgentTraceContext context) =>
        RecordPairAsync(call, context with { Round = 0, Attempt = 0 }, OperationalTraceStage.InvocationStarted, null,
            roundCall, context, OperationalTraceStage.RoundStarted, null);

    internal Task RecordValidationCorrectionAsync(AgentCall call, AgentTraceContext context, OperationalDecision rejection) =>
        RecordPairAsync(call, context, OperationalTraceStage.ValidationRejected, rejection,
            call, context, OperationalTraceStage.CorrectionAppended,
            new OperationalDecision("Validation", "CorrectionAppended", WillRetry: true));

    private async Task RecordPairAsync(AgentCall firstCall, AgentTraceContext firstContext, OperationalTraceStage firstStage,
        OperationalDecision? firstDecision, AgentCall secondCall, AgentTraceContext secondContext,
        OperationalTraceStage secondStage, OperationalDecision? secondDecision)
    {
        if (activity is not IObservatoryObservationPairWriter pairs)
        {
            await RecordCoreAsync(firstCall, firstContext, firstStage, null, null, firstDecision);
            await RecordCoreAsync(secondCall, secondContext, secondStage, null, null, secondDecision);
            return;
        }

        try
        {
            var first = CreateEvent(firstCall, firstContext, firstStage, null, null, firstDecision);
            var second = CreateEvent(secondCall, secondContext, secondStage, null, null, secondDecision);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await pairs.AppendPairAsync(first, second, timeout.Token);
            await notifier.NotifyAsync(firstCall.ProjectId, timeout.Token);
        }
        catch (Exception)
        {
            // Optional pair failure is not retried: the commit may already have completed.
            LogObservationUnavailable(firstContext.InvocationId, firstStage);
            LogObservationUnavailable(secondContext.InvocationId, secondStage);
        }
    }

    private ActivityEvent CreateEvent(AgentCall call, AgentTraceContext context, OperationalTraceStage stage,
        string? leaseId, OllamaRoundMetadata? provider, OperationalDecision? decision)
    {
        // No prompt, response, policy, tool argument/result, path or free-form failure text.
        // Counts are host-side message counts, not actual provider token counts.
        var payload = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            stage = stage.ToString(),
            round = context.Round,
            attempt = context.Attempt,
            leaseId,
            hostMessageCount = stage == OperationalTraceStage.RoundStarted ? (int?)call.Messages.Count : null,
            provider,
            decision,
            workBinding = ValidWorkBinding(call),
            contextManifest = stage == OperationalTraceStage.RoundStarted ? call.ContextManifest : null,
        }, JsonSerializerOptions.Web);
        return ActivityEvent.Create(call.ProjectId, "ObservatoryInvocationObserved",
            clock.GetUtcNow(), new ActivityDetails(ActivityActors.From(call.Role),
                ReferenceType: "ObservatoryInvocation", ReferenceId: context.InvocationId,
                SourceSha256: call.SourceSha256, Model: call.Model, PayloadJson: payload));
    }

    private static AgentWorkBinding? ValidWorkBinding(AgentCall call) =>
        call.WorkBinding is { } binding && HexId.IsValid(binding.RunId) && HexId.IsValid(binding.JobId) &&
        ImplementationOutline.IsTaskId(binding.WorkItemId) &&
        call.ReferenceId == EngineeringRunState.ReferenceFor(binding.RunId, binding.WorkItemId)
            ? binding : null;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Optional invocation observation unavailable: {InvocationId} {Stage}")]
    private partial void LogObservationUnavailable(string invocationId, OperationalTraceStage stage);
}
