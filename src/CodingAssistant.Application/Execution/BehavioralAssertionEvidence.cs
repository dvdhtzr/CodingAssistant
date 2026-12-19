using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

// Static evaluator evidence only. Neither a matched sequence nor a projection is approval.
public sealed record BehavioralAssertionOperation(string Kind, string Target, string Value);
public sealed record BehavioralAssertionStep(BehavioralAssertionOperation Operation, int SourceLine);
public sealed record BehavioralAssertionCase(string Name, int StartLine, int EndLine,
    IReadOnlyList<BehavioralAssertionStep> Steps, IReadOnlyList<string> DriverRequirements);
public sealed record BehavioralAssertionProjection(string Version, string EvaluatorSha256,
    IReadOnlyList<BehavioralAssertionCase> Cases)
{
    public string ProjectionSha256 => CanonicalJson.Hash(new { Version, EvaluatorSha256, Cases }).Value;
}

public interface IBehavioralAssertionProjector
{
    BehavioralAssertionProjection Project(string evaluatorSource);
}

public sealed record BehavioralCaseObligations(string CaseName, IReadOnlyList<BehavioralAssertionOperation>? Operations);
public sealed record BehavioralCriterionObligations(string CriterionId, IReadOnlyList<BehavioralCaseObligations>? Cases);
public sealed record BehavioralCoveragePreviewRequest(BehavioralReviewRequest? Review,
    IReadOnlyList<BehavioralCriterionObligations>? Obligations);
public sealed record BehavioralCaseMatch(string CaseName, string Status, string? ObligationsSha256,
    IReadOnlyList<BehavioralAssertionOperation>? ProposedOperations, IReadOnlyList<string> DriverRequirements);
public sealed record BehavioralCriterionMatch(string CriterionId, string CriterionText, IReadOnlyList<BehavioralCaseMatch> Cases);
public sealed record BehavioralCoveragePreview(string ProjectId, string RunId, string SourceSha256, string LineageSha256,
    string PlanSha256, string SpecificationSha256, string ArchitectureSha256,
    string InputSha256, string ContractSha256, BehavioralAssertionProjection Projection,
    IReadOnlyList<BehavioralCriterionMatch> Criteria, string PreviewSha256)
{
    public bool StaticSequencesMatch => Criteria.Count > 0 && Criteria.All(c => c.Cases.Count > 0 &&
        c.Cases.All(m => m.Status == "ExactSequenceMatch"));
    public bool MappingApproved => false;
    public bool DriverQualified => false;
    public bool CoverageAuthorized => false;
    public bool ExecutionEnabled => false;
    public bool RuntimeQualified => false;
    public bool ProductAccepted => false;
}

/// <summary>Read-only proposal inspection. Full case equality is intentionally conservative.
/// The caller proposes operations; the host never infers prose completeness or accepts driver attestations here.</summary>
public sealed class BehavioralCoveragePreviewService(IEngineeringVerificationReader reader,
    IBehavioralContractInspector inspector, IBehavioralAssertionProjector projector)
{
    public async Task<BehavioralCoveragePreview> PreviewAsync(ProjectId project, BehavioralCoveragePreviewRequest request,
        CancellationToken cancellation)
    {
        var run = HexId.Require(request.Review?.RunId);
        var source = await reader.ReadAsync(project, run, cancellation);
        return Capture(project, source, request, inspector, projector);
    }

    public static BehavioralCoveragePreview Capture(ProjectId project, VerificationSource source,
        BehavioralCoveragePreviewRequest request, IBehavioralContractInspector inspector, IBehavioralAssertionProjector projector)
    {
        var review = request.Review ?? throw new DomainException(ErrorCode.InvalidInput);
        var run = HexId.Require(review.RunId);
        var sourceHash = Sha256Hex.Parse(review.SourceSha256).Value;
        var lineage = Sha256Hex.Parse(review.LineageSha256).Value;
        var input = inspector.Capture(source, review);
        var projection = projector.Project(input.EvaluatorSource);
        if (projection.EvaluatorSha256 != input.EvaluatorSha256)
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        var proposed = request.Obligations;
        if (proposed is null || proposed.Count != input.Criteria.Count || proposed.Any(c => c is null || c.Cases is null) ||
            proposed.Select(c => c.CriterionId).Distinct(StringComparer.Ordinal).Count() != proposed.Count)
        {
            throw new DomainException(ErrorCode.EvaluationContractCoverageInvalid);
        }

        var matches = input.Criteria.Select(criterion =>
        {
            var candidate = proposed.SingleOrDefault(c => c.CriterionId == criterion.Id)
                ?? throw new DomainException(ErrorCode.EvaluationContractCoverageInvalid);
            var cases = candidate.Cases!;
            if (cases.Count != criterion.Cases.Count || cases.Any(c => c is null) ||
                !cases.Select(c => c.CaseName).ToHashSet(StringComparer.Ordinal).SetEquals(criterion.Cases) ||
                cases.Select(c => c.CaseName).Distinct(StringComparer.Ordinal).Count() != cases.Count)
            {
                throw new DomainException(ErrorCode.EvaluationContractCoverageInvalid);
            }

            return new BehavioralCriterionMatch(criterion.Id, criterion.Text, criterion.Cases.Select(name =>
            {
                var actual = projection.Cases.Single(c => c.Name == name);
                var operations = cases.Single(c => c.CaseName == name).Operations;
                if (operations is not null && (operations.Count > 64 || operations.Any(o => o is null ||
                    o.Kind is null || o.Kind.Length is < 1 or > 64 || o.Kind.Any(char.IsControl) ||
                    o.Target is null || o.Target.Length is < 1 or > 64 || o.Target.Any(char.IsControl) ||
                    o.Value is null || o.Value.Length > 256 || o.Value.Any(char.IsControl))))
                {
                    throw new DomainException(ErrorCode.EvaluationContractCoverageInvalid);
                }

                var status = operations is null || operations.Count == 0 ? "UnsupportedOrMissing" :
                    operations.SequenceEqual(actual.Steps.Select(s => s.Operation)) ? "ExactSequenceMatch" : "SequenceMismatch";
                return new BehavioralCaseMatch(name, status, operations is null ? null : CanonicalJson.Hash(operations).Value,
                    operations?.ToArray(), actual.DriverRequirements);
            }).ToArray());
        }).ToArray();

        var hash = CanonicalJson.Hash(new
        {
            project = project.Value,
            run,
            sourceHash,
            lineage,
            source.State.Run.PlanSha256,
            source.State.Run.SpecificationSha256,
            source.State.Run.ArchitectureSha256,
            input.InputSha256,
            input.ContractSha256,
            projection = projection.ProjectionSha256,
            criteria = matches,
        }).Value;
        return new(project.Value, run, sourceHash, lineage, source.State.Run.PlanSha256, source.State.Run.SpecificationSha256,
            source.State.Run.ArchitectureSha256, input.InputSha256, input.ContractSha256, projection, matches, hash);
    }
}
