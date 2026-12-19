using CodingAssistant.Domain.Planning;

namespace CodingAssistant.Domain.Review;

public sealed record QaImplementationIndicator(string Path, string SourceSha256, string SourceExcerpt, string Explanation);

public sealed record QaCriterionCoverage(QaCriterion Criterion, string StaticStatus, int ConcernCount,
    IReadOnlyList<QaImplementationIndicator> ImplementationIndicators)
{
    public string VerificationStatus => "RequiresTesting";
}

/// <summary>Project exact criterion identities over accepted static QA reports; never infer a test pass.</summary>
public static class QaAcceptanceProjection
{
    public static IReadOnlyList<QaCriterionCoverage> Build(ImplementationPlan plan, IReadOnlyList<QaReviewFile> reports) =>
        QaReviewContract.Criteria(plan).Select(criterion =>
        {
            var count = reports.SelectMany(report => report.Assessment.Findings
                .Where(f => f.CriterionId == criterion.Id && f.Requirement == criterion.Requirement)
                .Select(f => (report.Path, Finding: f))).Distinct().Count();
            var indicators = reports.SelectMany(report => report.Assessment.ImplementationEvidence
                .Where(e => e.CriterionId == criterion.Id)
                .Select(e => new QaImplementationIndicator(report.Path, report.SourceSha256, e.SourceExcerpt, e.Explanation)))
                .DistinctBy(e => (e.Path, e.SourceExcerpt)).ToArray();
            var status = count > 0
                ? (indicators.Length > 0 ? "EvidenceAndConcern" : "StaticConcern")
                : (indicators.Length > 0 ? "ImplementationEvidence" : "NoLinkedConcern");
            return new QaCriterionCoverage(criterion, status, count, indicators);
        }).ToArray();
}
