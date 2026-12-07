using CodingAssistant.Application.Engineering;

namespace CodingAssistant.Application.Execution;

/// <summary>Host-internal, non-executing binder input built from a current trusted database snapshot.</summary>
public sealed record NativeEvaluationPlanningInput(string BindingSha256, string Payload);

public interface INativeEvaluationPlanning
{
    NativeEvaluationPlanningInput Capture(VerificationSource source, ReviewedBehavioralContract contract, string receiptName);
}
