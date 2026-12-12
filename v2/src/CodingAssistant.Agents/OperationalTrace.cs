using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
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

    // Pending rows exist only across an adjacent in-process transition. No background
    // queue, long-lived connection, inference or asynchronous validation is retained here.
    private readonly ConditionalWeakTable<AgentObservationHealth, ActivityEvent[]> _pending = new();

    private bool CanBatch(AgentTraceContext context) =>
        context.BatchAdjacentObservations && activity is IObservatoryObservationBatchWriter;

    private async Task RecordCoreAsync(AgentCall call, AgentTraceContext context, OperationalTraceStage stage,
        string? leaseId, OllamaRoundMetadata? provider, OperationalDecision? decision)
    {
        if (context.ObservationHealth.WritesSuppressed)
        {
            return;
        }

        try
        {
            var row = CreateEvent(call, context, stage, leaseId, provider, decision);
            if (CanBatch(context) && stage == OperationalTraceStage.TransportReturned &&
                context.Path == AgentObservationPath.Pipeline && !_pending.TryGetValue(context.ObservationHealth, out _))
            {
                _pending.Add(context.ObservationHealth, [row]);
                return;
            }

            await WriteAsync(call.ProjectId, context, stage, [row]);
        }
        catch (Exception)
        {
            SuppressWrites(context, stage);
        }
    }

    internal Task RecordInitialRoundAsync(AgentCall call, AgentCall roundCall, AgentTraceContext context) =>
        RecordPairAsync(call, context with { Round = 0, Attempt = 0 }, OperationalTraceStage.InvocationStarted, null,
            roundCall, context, OperationalTraceStage.RoundStarted, null, defer: CanBatch(context));

    internal Task RecordValidationCorrectionAsync(AgentCall call, AgentTraceContext context, OperationalDecision rejection) =>
        RecordPairAsync(call, context, OperationalTraceStage.ValidationRejected, rejection,
            call, context, OperationalTraceStage.CorrectionAppended,
            new OperationalDecision("Validation", "CorrectionAppended", WillRetry: true));

    private async Task RecordPairAsync(AgentCall firstCall, AgentTraceContext firstContext, OperationalTraceStage firstStage,
        OperationalDecision? firstDecision, AgentCall secondCall, AgentTraceContext secondContext,
        OperationalTraceStage secondStage, OperationalDecision? secondDecision, bool defer = false)
    {
        if (firstContext.ObservationHealth.WritesSuppressed)
        {
            return;
        }

        if (activity is not IObservatoryObservationPairWriter && !CanBatch(firstContext))
        {
            await RecordCoreAsync(firstCall, firstContext, firstStage, null, null, firstDecision);
            await RecordCoreAsync(secondCall, secondContext, secondStage, null, null, secondDecision);
            return;
        }

        try
        {
            var first = CreateEvent(firstCall, firstContext, firstStage, null, null, firstDecision);
            var second = CreateEvent(secondCall, secondContext, secondStage, null, null, secondDecision);
            if (defer && !_pending.TryGetValue(firstContext.ObservationHealth, out _))
            {
                _pending.Add(firstContext.ObservationHealth, [first, second]);
                return;
            }

            await WriteAsync(firstCall.ProjectId, firstContext, firstStage, [first, second]);
        }
        catch (Exception)
        {
            SuppressWrites(firstContext, firstStage);
        }
    }

    // Called before the scheduler actually waits or validation becomes asynchronous.
    // A failure consumes the pending rows and suppresses subsequent optional writes.
    internal async Task FlushAsync(AgentCall call, AgentTraceContext context)
    {
        try
        {
            if (_pending.TryGetValue(context.ObservationHealth, out _))
            {
                await WriteAsync(call.ProjectId, context, OperationalTraceStage.RoundStarted, []);
            }
        }
        catch (Exception)
        {
            SuppressWrites(context, OperationalTraceStage.RoundStarted);
        }
    }

    private async Task WriteAsync(ProjectId project, AgentTraceContext context, OperationalTraceStage stage,
        ActivityEvent[] rows)
    {
        if (_pending.TryGetValue(context.ObservationHealth, out var pending))
        {
            _pending.Remove(context.ObservationHealth);
            rows = [.. pending, .. rows];
        }

        if (rows.Length == 0 || context.ObservationHealth.WritesSuppressed)
        {
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            if (rows.Length == 1)
            {
                await activity.AppendAsync(rows[0], timeout.Token);
            }
            else if (CanBatch(context) && activity is IObservatoryObservationBatchWriter batch)
            {
                await batch.AppendBatchAsync(rows, timeout.Token);
            }
            else if (rows.Length == 2 && activity is IObservatoryObservationPairWriter pairs)
            {
                await pairs.AppendPairAsync(rows[0], rows[1], timeout.Token);
            }
            else
            {
                throw new InvalidOperationException("Unsupported optional observation batch.");
            }
        }
        catch (Exception)
        {
            // Never retry an ambiguous commit or allow an optional write to replace the caller outcome.
            SuppressWrites(context, stage);
            return;
        }

        await NotifyAsync(project, context, stage, timeout.Token);
    }

    private void SuppressWrites(AgentTraceContext context, OperationalTraceStage stage)
    {
        _pending.Remove(context.ObservationHealth);
        if (context.ObservationHealth.SuppressWrites())
        {
            LogObservationUnavailable(context.InvocationId, stage);
        }
    }

    private async Task NotifyAsync(ProjectId project, AgentTraceContext context, OperationalTraceStage stage,
        CancellationToken cancellation)
    {
        if (context.ObservationHealth.HintsSuppressed)
        {
            return;
        }

        try
        {
            await notifier.NotifyAsync(project, cancellation);
        }
        catch (Exception)
        {
            // Notification is only a hint. Committed rows are still readable through reconciliation.
            if (context.ObservationHealth.SuppressHints())
            {
                LogHintsUnavailable(context.InvocationId, stage);
            }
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
            hostMessageCount = stage == OperationalTraceStage.RoundStarted ? call.TypedHistoryMessageCount ?? (int?)call.Messages.Count : null,
            provider,
            decision,
            workBinding = ValidWorkBinding(call),
            contextManifest = stage == OperationalTraceStage.RoundStarted ? call.ContextManifest : null,
        }, JsonSerializerOptions.Web);
        if (call.TypedHistoryMessageCount is not null || context.Operation is not null)
        {
            var additional = JsonNode.Parse(payload)!.AsObject();
            if (call.TypedHistoryMessageCount is not null)
            {
                additional["qualifiedProtocol"] = true;
            }

            if (context.Operation is { } operation && context.Path is { } path)
            {
                additional["operation"] = JsonSerializer.SerializeToNode(new
                {
                    id = operation.ToString(),
                    path = path.ToString(),
                    purpose = call.Purpose.ToString(),
                    referenceSha256 = Sha256Hex.Of(call.ReferenceId).Value,
                    knowledgeContextSha256 = Sha256Hex.IsValid(call.KnowledgeContextSha256) ? call.KnowledgeContextSha256
                        : operation == AgentObservationOperation.SolutionArchitectKnowledgeRecommendation && Sha256Hex.IsValid(call.SourceSha256)
                            ? call.SourceSha256 : null,
                }, JsonSerializerOptions.Web);
                if (stage == OperationalTraceStage.RoundStarted && context.RoleContext is { Count: > 0 and <= 80 } categories &&
                    categories.Count == call.Messages.Count)
                {
                    additional["roleContext"] = JsonSerializer.SerializeToNode(categories, JsonSerializerOptions.Web);
                }

                additional["operation"]!.AsObject()["policySha256"] =
                    Sha256Hex.Of(AgentRoster.Instructions(call.Role) + "\n" + call.Policy).Value;
                if (context.Path == AgentObservationPath.Pipeline && context.ContractMaxAttempts is >= 0 and <= 100 &&
                    context.ContractMaxConsultations is >= 0 and <= 100)
                {
                    additional["operation"]!.AsObject()["maxAttempts"] = context.ContractMaxAttempts.Value;
                    additional["operation"]!.AsObject()["maxConsultations"] = context.ContractMaxConsultations.Value;
                }

                if (operation is (AgentObservationOperation.LineageRecheck or AgentObservationOperation.RepairRecheck) &&
                    HexId.IsValid(call.ObservationJobId))
                {
                    additional["operation"]!.AsObject()["jobId"] = call.ObservationJobId;
                }
            }

            payload = additional.ToJsonString();
        }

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Optional invocation observation unavailable; subsequent writes suppressed: {InvocationId} {Stage}")]
    private partial void LogObservationUnavailable(string invocationId, OperationalTraceStage stage);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Optional invocation notification unavailable; subsequent hints suppressed: {InvocationId} {Stage}")]
    private partial void LogHintsUnavailable(string invocationId, OperationalTraceStage stage);
}
