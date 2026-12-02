using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Execution;

namespace CodingAssistant.CodeAtlas;

/// <summary>Reconstructs the identity from a fresh transactional source snapshot and trusted review evidence.</summary>
public sealed class NativeEvaluationInspector : INativeEvaluationInspector
{
    private static readonly JsonSerializerOptions WireOptions = new(JsonSerializerDefaults.Web);

    public NativeEvaluationIdentity Inspect(VerificationSource source, NativeEvaluationEvidence evidence) =>
        Reconstruct(source, evidence).Identity;

    public NativeTransportSnapshot CaptureTransport(VerificationSource source, NativeEvaluationEvidence evidence,
        NativeEvaluationReview review, NativeExecutionProposal proposal)
    {
        var (input, identity) = Reconstruct(source, evidence);
        proposal.RequireCurrent(review, identity);
        return new NativeTransportSnapshot(identity, proposal.Id, proposal.AuthorizationSha256,
            JsonSerializer.Serialize(input.Scope, WireOptions), JsonSerializer.Serialize(input.Criteria, WireOptions),
            evidence.Contract.GetRawText(), evidence.Preview.GetProperty("qualification").GetRawText(),
            Convert.ToBase64String(input.Archive.CopyBytes()), input.Scope.Files.Count);
    }

    private static (EvaluationPlanningInput Input, NativeEvaluationIdentity Identity) Reconstruct(
        VerificationSource source, NativeEvaluationEvidence evidence)
    {
        var scope = StaticWebVerificationScope.Preview(source);
        var input = EvaluationPlanningInput.Capture(source, scope.ReviewBindingSha256!);
        var receipt = new BehavioralReviewEvidence(evidence.ReviewId, evidence.ProjectId, evidence.State,
            evidence.EvaluatorSha256, evidence.ContractSha256, evidence.Contract);
        return (input, EvaluationReviewBinding.Prepare(input, receipt, evidence.Preview).Identity);
    }
}
