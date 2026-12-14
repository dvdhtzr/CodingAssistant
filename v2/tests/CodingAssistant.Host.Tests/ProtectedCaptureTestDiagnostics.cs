using System.Collections.Concurrent;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Observatory;
using Microsoft.Extensions.DependencyInjection;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace CodingAssistant.Host.Tests;

/// <summary>Fixture-only instrumentation of the actual registered protected capture service.
/// Records no payloads, exception messages, paths, policy secrets or key material.</summary>
internal sealed class ProtectedCaptureTestDiagnostics
{
    private readonly ConcurrentQueue<string> _operations = new();

    internal void Install(IServiceCollection services)
    {
        var descriptor = services.Last(d => d.ServiceType == typeof(IProtectedRoundCapture));
        var factory = descriptor.ImplementationFactory ??
            throw new InvalidOperationException("Expected actual protected capture registration.");
        services.Remove(descriptor);
        services.AddSingleton<IProtectedRoundCapture>(provider =>
            new TimedCapture((IProtectedRoundCapture)factory(provider), this));
    }

    internal string Describe(IEnumerable<string> retained) =>
        Environment.NewLine + "Retained capture identities: " + string.Join(", ", retained.Order(StringComparer.Ordinal)) +
        Environment.NewLine + "Capture admission/write outcomes (metadata only):" + Environment.NewLine +
        string.Join(Environment.NewLine, _operations);

    private async Task<T> ObserveAsync<T>(AgentCall call, string operation, Func<Task<T>> action,
        Func<T, string> outcome, CancellationToken cancellation)
    {
        var start = Stopwatch.GetTimestamp();
        var result = "Unknown";
        try
        {
            var value = await action();
            result = outcome(value);
            return value;
        }
        catch (OperationCanceledException)
        {
            result = cancellation.IsCancellationRequested ? "CancelledBudgetOrCaller" : "CancelledOther";
            throw;
        }
        catch (Exception error)
        {
            result = error.GetType().Name;
            throw;
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            _operations.Enqueue(FormattableString.Invariant(
                $"{operation} invocation={call.Trace?.InvocationId ?? "none"} round={call.Trace?.Round ?? 0} outcome={result} elapsedMs={elapsed:F1} tokenCancelled={cancellation.IsCancellationRequested}"));
        }
    }

    private sealed class TimedCapture(IProtectedRoundCapture inner, ProtectedCaptureTestDiagnostics diagnostics)
        : IProtectedRoundCapture
    {
        public Task<RecordingPolicy?> BeginAsync(AgentCall call, string leaseId, CancellationToken cancellation) =>
            diagnostics.ObserveAsync(call, "Begin", () => inner.BeginAsync(call, leaseId, cancellation),
                policy => policy is null ? "Denied" : "Admitted", cancellation);

        public Task<bool> RecordAsync(AgentCall call, string leaseId, RecordingPolicy policy, string requestBody,
            string responseBody, string? answer, CancellationToken cancellation) =>
            diagnostics.ObserveAsync(call, "RecordRound", () => inner.RecordAsync(call, leaseId, policy,
                requestBody, responseBody, answer, cancellation), saved => saved ? "Saved" : "Refused", cancellation);

        public Task<bool> RecordConsultationAsync(AgentCall call, string leaseId, RecordingPolicy policy, int ordinal,
            AtlasInspection inspection, string request, string result, CancellationToken cancellation) =>
            diagnostics.ObserveAsync(call, "RecordConsultation", () => inner.RecordConsultationAsync(call, leaseId,
                policy, ordinal, inspection, request, result, cancellation), saved => saved ? "Saved" : "Refused", cancellation);

        public Task<bool> RecordQualifiedAsync(AgentCall call, NativeEngineerScope scope, string leaseId,
            RecordingPolicy policy, QualifiedRoundContent content, CancellationToken cancellation) =>
            diagnostics.ObserveAsync(call, "RecordQualifiedRound",
                () => inner.RecordQualifiedAsync(call, scope, leaseId, policy, content, cancellation),
                saved => saved ? "Saved" : "Refused", cancellation);

        public Task<bool> RecordQualifiedConsultationAsync(AgentCall call, NativeEngineerScope scope, string leaseId,
            RecordingPolicy policy, int ordinal, AtlasInspection inspection, QualifiedNativeCall? nativeCall,
            string? legacyRequest, string result, CancellationToken cancellation) =>
            diagnostics.ObserveAsync(call, "RecordQualifiedConsultation",
                () => inner.RecordQualifiedConsultationAsync(call, scope, leaseId, policy, ordinal, inspection,
                    nativeCall, legacyRequest, result, cancellation),
                saved => saved ? "Saved" : "Refused", cancellation);
    }
}
