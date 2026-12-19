using System.Globalization;
using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.CodeAtlas;

public sealed record EvaluationCriterion(string Id, string Text);

/// <summary>Non-executable input captured from one trusted verification snapshot.</summary>
public sealed class EvaluationPlanningInput
{
    private EvaluationPlanningInput(StaticWebVerificationScopePreview scope, StaticWebSourceArchive archive,
        IReadOnlyList<EvaluationCriterion> criteria)
    {
        Scope = scope with { Files = Array.AsReadOnly(scope.Files.ToArray()), Blockers = Array.AsReadOnly(scope.Blockers.ToArray()) };
        Archive = archive;
        Criteria = Array.AsReadOnly(criteria.ToArray());
        CriteriaSha256 = CanonicalJson.Hash(Criteria).Value;
        BindingSha256 = CanonicalJson.Hash(new
        {
            schemaVersion = 1,
            kind = "evaluation-planning-input-only",
            archive.BindingSha256,
            CriteriaSha256,
            scope.PlanSha256,
        }).Value;
    }

    public StaticWebVerificationScopePreview Scope { get; }
    public StaticWebSourceArchive Archive { get; }
    public IReadOnlyList<EvaluationCriterion> Criteria { get; }
    public string CriteriaSha256 { get; }
    public string BindingSha256 { get; }
    public bool ExecutionEnabled => false;

    public static EvaluationPlanningInput Capture(VerificationSource source, string expectedReviewBindingSha256)
    {
        var scope = StaticWebVerificationScope.Preview(source);
        var archive = StaticWebSourceArchive.Build(source, expectedReviewBindingSha256);
        var plan = source.State.Planning.RequireCurrentApprovedPlan();
        try
        {
            if (plan.OutlineJson.Length > 32000)
            {
                throw new DomainException(ErrorCode.EvaluationCriteriaInvalid);
            }

            using var stored = JsonDocument.Parse(plan.OutlineJson);
            var outline = plan.Outline;
            // Detect duplicate/unknown stored keys before typed deserialization can erase them.
            if (!CanonicalJson.Canonicalize(stored.RootElement).AsSpan().SequenceEqual(
                    CanonicalJson.Canonicalize(JsonSerializer.SerializeToElement(outline))))
            {
                throw new DomainException(ErrorCode.EvaluationCriteriaInvalid);
            }

            var validated = ImplementationOutline.Validate(outline);
            // Approval names the actual outline, not just a digest column which could have gone stale.
            var originalHash = CanonicalJson.Hash(outline).Value;
            if (originalHash != CanonicalJson.Hash(validated).Value ||
                plan.PlanSha256 != scope.PlanSha256 || plan.PlanSha256 != CanonicalJson.Hash(new
                {
                    schemaVersion = ImplementationPlan.SchemaVersion,
                    projectId = plan.ProjectId.Value,
                    revision = plan.Revision,
                    specificationVersion = plan.SpecificationVersion,
                    specificationSha256 = plan.SpecificationSha256,
                    architectureSha256 = plan.ArchitectureSha256,
                    model = plan.Model,
                    outline,
                }).Value)
            {
                throw new DomainException(ErrorCode.SourceScopeChanged);
            }

            var criteria = outline.Tasks.SelectMany(task => task.AcceptanceCriteria.Select((criterion, index) =>
                new EvaluationCriterion(task.Id + ":" + (index + 1).ToString(CultureInfo.InvariantCulture), criterion)))
                .OrderBy(c => c.Id, StringComparer.Ordinal).ToArray();
            // The legacy binder disallows embedded control characters; never trim/rewrite an approved criterion.
            if (criteria.Length is < 1 or > 64 ||
                criteria.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count() != criteria.Length ||
                criteria.Any(c => !CleanText(c.Id, 200) || !CleanText(c.Text, 2000)))
            {
                throw new DomainException(ErrorCode.EvaluationCriteriaInvalid);
            }

            if (archive.ScopeSha256 != scope.ScopeSha256 || archive.ReviewBindingSha256 != scope.ReviewBindingSha256)
            {
                throw new DomainException(ErrorCode.SourceScopeChanged);
            }

            return new EvaluationPlanningInput(scope, archive, criteria);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException ||
            exception is DomainException domain && domain.Error == ErrorCode.ModelOutputRejected)
        {
            throw new DomainException(ErrorCode.EvaluationCriteriaInvalid);
        }
    }

    private static bool CleanText(string text, int max) =>
        text.Length > 0 && text.Length <= max && text == text.Trim() &&
        !text.Any(c => c is <= '\u001f' or '\u007f');
}
