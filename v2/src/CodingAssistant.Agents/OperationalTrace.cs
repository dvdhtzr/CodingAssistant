using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Domain.Activity;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Agents;

/// <summary>Host-observed stages only. A candidate acceptance is not a source commit.</summary>
public enum OperationalTraceStage
{
    InvocationStarted,
    RoundStarted,
    LeaseLinked,
    TransportReturned,
    TransportRejected,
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
    public async Task RecordAsync(AgentCall call, AgentTraceContext context, OperationalTraceStage stage,
        string? leaseId = null)
    {
        try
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
            });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await activity.AppendAsync(ActivityEvent.Create(call.ProjectId, "ObservatoryInvocationObserved",
                clock.GetUtcNow(), new ActivityDetails(ActivityActors.From(call.Role),
                    ReferenceType: "ObservatoryInvocation", ReferenceId: context.InvocationId,
                    SourceSha256: call.SourceSha256, Model: call.Model, PayloadJson: payload)), timeout.Token);
            await notifier.NotifyAsync(call.ProjectId, timeout.Token);
        }
        catch (Exception)
        {
            // Do not log exception contents or fail the underlying operation. Missing observations
            // remain missing; a consumer cannot infer a complete invocation from these rows alone.
            LogObservationUnavailable(context.InvocationId, stage);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Optional invocation observation unavailable: {InvocationId} {Stage}")]
    private partial void LogObservationUnavailable(string invocationId, OperationalTraceStage stage);
}
