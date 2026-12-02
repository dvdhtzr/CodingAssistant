using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Execution;

namespace CodingAssistant.CodeAtlas;

/// <summary>Reconstructs the identity from a fresh transactional source snapshot and trusted review evidence.</summary>
public sealed class NativeEvaluationInspector : INativeEvaluationInspector
{
    public NativeEvaluationIdentity Inspect(VerificationSource source, NativeEvaluationEvidence evidence)
    {
        var scope = StaticWebVerificationScope.Preview(source);
        var input = EvaluationPlanningInput.Capture(source, scope.ReviewBindingSha256!);
        var receipt = new BehavioralReviewEvidence(evidence.ReviewId, evidence.ProjectId, evidence.State,
            evidence.EvaluatorSha256, evidence.ContractSha256, evidence.Contract);
        return EvaluationReviewBinding.Prepare(input, receipt, evidence.Preview).Identity;
    }
}
