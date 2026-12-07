using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain.Execution;

namespace CodingAssistant.Application.Execution;

/// <summary>Host-owned reviewed contract and binder preview, read from trusted persistence.
/// Not an HTTP DTO, model output or independent qualification.</summary>
public sealed record NativeEvaluationEvidence(string ReviewId, string ProjectId, string State,
    string EvaluatorSha256, string ContractSha256, JsonElement Contract, JsonElement Preview, string? CoverageAuthoritySha256 = null);

public interface INativeEvaluationInspector
{
    NativeEvaluationIdentity Inspect(VerificationSource source, NativeEvaluationEvidence evidence);

    NativeTransportSnapshot CaptureTransport(VerificationSource source, NativeEvaluationEvidence evidence,
        NativeEvaluationReview review, NativeExecutionProposal proposal);
}
