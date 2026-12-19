using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.CodeAtlas;

/// <summary>Build the exact legacy wire input without admitting or extracting generated source.</summary>
public sealed class NativeEvaluationPlanning : INativeEvaluationPlanning
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    public NativeEvaluationPlanningInput Capture(VerificationSource source, ReviewedBehavioralContract contract, string receiptName)
    {
        var scope = StaticWebVerificationScope.Preview(source);
        var input = EvaluationPlanningInput.Capture(source, scope.ReviewBindingSha256!);
        if (contract.ProjectId != scope.TaskId || contract.RunId != scope.EngineeringRunId ||
            contract.ContractSha256 != EvaluationReviewBinding.ContractIdentity(input, contract.EvaluatorSha256, contract.Contract))
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        var payload = JsonSerializer.Serialize(new
        {
            operation = "prepare-admission",
            receiptName,
            currentScope = input.Scope,
            criteria = input.Criteria,
            reviewedContract = contract.Contract,
            archiveBase64 = Convert.ToBase64String(input.Archive.CopyBytes()),
        }, Wire);
        return new(CanonicalJson.Hash(new
        {
            input.BindingSha256,
            contract.ReviewId,
            contract.ContractSha256,
            contract.EvaluatorSha256,
            contract.CoverageAuthoritySha256,
            payloadSha256 = Sha256Hex.Of(payload).Value,
        }).Value, payload);
    }
}
