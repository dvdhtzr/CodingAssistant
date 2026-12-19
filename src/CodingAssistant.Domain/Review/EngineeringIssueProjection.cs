using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Review;

/// <summary>A literal static finding, not a verified defect. Identity excludes review ID so exact repeats group.</summary>
public sealed record EngineeringFinding(string Origin, string Path, string FileSha256, string Severity, string Category,
    int? Line, string Requirement, string Evidence, string Recommendation, string? Verification,
    string? CriterionId, string? SourceExcerpt)
{
    public string Id(string projectId, string runId, string sourceSha256, string planSha256) =>
        CanonicalJson.Hash(new
        {
            schema = 1,
            projectId,
            runId,
            sourceSha256,
            planSha256,
            finding = this,
        }).Value;
}

public sealed record EngineeringFindingReference(string ReviewId, string Path, int FindingIndex,
    string FileSha256, string LeaseId, string ResponseSha256, bool Current, bool LatestReview);

public sealed record EngineeringIssue(string Id, EngineeringFinding Finding, IReadOnlyList<EngineeringFindingReference> References,
    IReadOnlyList<IssueDispositionRecord>? Dispositions = null)
{
    public bool LatestReview => References.Any(r => r.LatestReview && r.Current);

    // Only an owner disposition bound to the current references changes this. Reviews and repairs never do.
    public string State => IssueDispositionState.Derive(this, Dispositions ?? []);

    public bool Verified => false;
}

public sealed record FindingOccurrence(EngineeringFinding Finding, EngineeringFindingReference Reference);

public static class EngineeringIssueProjection
{
    public static IReadOnlyList<FindingOccurrence> Lead(string reviewId, IReadOnlyList<LeadReviewFile> reports,
        bool current, bool latest) =>
        reports.SelectMany(report => report.Assessment.Findings.Select((finding, index) =>
            new FindingOccurrence(new EngineeringFinding(AgentRole.LeadSoftwareEngineer.ToString(),
                report.Path, report.SourceSha256, finding.Severity, finding.Category, finding.Line,
                finding.Impact, finding.Evidence, finding.Resolution, finding.Verification, null, finding.Evidence),
                new EngineeringFindingReference(reviewId, report.Path, index, report.SourceSha256, report.LeaseId,
                    report.ResponseSha256, current, latest)))).ToArray();

    public static IReadOnlyList<FindingOccurrence> Qa(string reviewId, IReadOnlyList<QaReviewFile> reports,
        bool current, bool latest) =>
        reports.SelectMany(report => report.Assessment.Findings.Select((finding, index) =>
            new FindingOccurrence(new EngineeringFinding(AgentRole.QaEngineer.ToString(),
                report.Path, report.SourceSha256, finding.Severity, "Acceptance", null,
                finding.Requirement, finding.Evidence, finding.Recommendation, null, finding.CriterionId, finding.SourceExcerpt),
                new EngineeringFindingReference(reviewId, report.Path, index, report.SourceSha256, report.LeaseId,
                    report.ResponseSha256, current, latest)))).ToArray();

    public static IReadOnlyList<EngineeringIssue> Group(ProjectId projectId, string runId, string sourceSha256,
        string planSha256, IReadOnlyList<FindingOccurrence> occurrences) =>
        occurrences.GroupBy(o => o.Finding.Id(projectId.Value, runId, sourceSha256, planSha256), StringComparer.Ordinal)
            .Select(g => new EngineeringIssue(g.Key, g.First().Finding,
                g.Select(o => o.Reference).Distinct().OrderBy(r => r.ReviewId, StringComparer.Ordinal)
                    .ThenBy(r => r.FindingIndex).ToArray()))
            .OrderBy(issue => issue.Finding.Path, StringComparer.Ordinal).ThenBy(issue => issue.Id, StringComparer.Ordinal).ToArray();
}
