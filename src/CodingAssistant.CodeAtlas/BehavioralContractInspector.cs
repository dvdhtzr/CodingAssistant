using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.CodeAtlas;

/// <summary>Reads the actual bundled trusted evaluator as data. Never executes it or accepts evaluator bytes from HTTP.</summary>
public sealed class BehavioralContractInspector : IBehavioralContractInspector
{
    public BehavioralContractInput Capture(VerificationSource source, BehavioralReviewRequest request)
    {
        BoundedSourceDiagnostic.RequireCurrent(source);
        var scope = StaticWebVerificationScope.Preview(source);
        var input = EvaluationPlanningInput.Capture(source, scope.ReviewBindingSha256!);
        if (request.RunId != scope.EngineeringRunId || request.SourceSha256 != scope.SourceFingerprint ||
            request.LineageSha256 != source.LineageSha256 || request.Mappings is null ||
            request.Mappings.Count != input.Criteria.Count || request.Mappings.Any(m => m is null || m.Cases is null) ||
            request.Mappings.Select(m => m.CriterionId).Distinct(StringComparer.Ordinal).Count() != input.Criteria.Count)
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        using var stream = typeof(BehavioralContractInspector).Assembly.GetManifestResourceStream("Behavioral.CalculationJournal")
            ?? throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        if (bytes.Length is < 1 or > 32000)
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        // Match the pinned Node binder's LF-normalized UTF-8 evaluator identity on Windows and Linux.
        var evaluatorSource = Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n", StringComparison.Ordinal);
        var evaluator = Sha256Hex.Of(evaluatorSource).Value;
        var criteria = input.Criteria.Select(c =>
        {
            var mapping = request.Mappings.SingleOrDefault(m => m.CriterionId == c.Id)
                ?? throw new DomainException(ErrorCode.EvaluationContractCoverageInvalid);
            return new BehavioralCriterion(c.Id, c.Text, mapping.Cases.Order(StringComparer.Ordinal).ToArray());
        }).ToArray();
        var contract = JsonSerializer.SerializeToElement(new
        {
            contractId = EvaluationContractCoverage.ContractId,
            planSha256 = scope.PlanSha256,
            specificationSha256 = scope.SpecificationSha256,
            architectureSha256 = scope.ArchitectureSha256,
            mappings = criteria.Select(c => new { criterionId = c.Id, criterionText = c.Text, cases = c.Cases }),
        });
        var hash = EvaluationReviewBinding.ContractIdentity(input, evaluator, contract);
        return new(input.BindingSha256, hash, evaluator, criteria, evaluatorSource, contract);
    }
}
