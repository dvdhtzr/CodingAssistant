using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;

namespace CodingAssistant.Domain.Review;

public sealed record QaFinding(string Severity, string Requirement, string Evidence, string Recommendation,
    string? CriterionId = null, string? SourceExcerpt = null);

public sealed record QaImplementationEvidence(string CriterionId, string SourceExcerpt, string Explanation);

public sealed record QaCrossFileObservation(string CriterionId, string CausePath, string CauseExcerpt, string Explanation);

public sealed record QaFileAssessment(string Summary, IReadOnlyList<QaFinding> Findings, IReadOnlyList<string> ManualChecks,
    IReadOnlyList<QaImplementationEvidence> ImplementationEvidence, IReadOnlyList<QaCrossFileObservation> CrossFileObservations)
{
    public bool Verified => false;
}

public sealed record QaCriterion(string Id, string WorkItemId, string WorkItemTitle, string Requirement);

public static class QaReviewContract
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8,
    };

    public static IReadOnlyList<QaCriterion> Criteria(ImplementationPlan plan) =>
        plan.Outline.Tasks.SelectMany(item => item.AcceptanceCriteria.Select((text, index) =>
            new QaCriterion(item.Id + ":" + (index + 1).ToString(CultureInfo.InvariantCulture), item.Id, item.Title, text))).ToArray();

    /// <summary>Only complete companion web files fitting the prompt budget are supplied. Inventory is not evidence.</summary>
    public static IReadOnlyList<EngineeringSourceFile> Companions(ArchitectureBinding architecture,
        EngineeringSourceFile primary, IReadOnlyList<EngineeringSourceFile> files)
    {
        var admitted = new List<EngineeringSourceFile>();
        if (!architecture.StaticWeb)
        {
            return admitted;
        }

        foreach (var file in files.Where(f => f.Path != primary.Path &&
            Path.GetExtension(f.Path).ToLowerInvariant() is ".html" or ".css" or ".js").OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            admitted.Add(file);
            if (CompanionJson(admitted).Length > 8000)
            {
                admitted.RemoveAt(admitted.Count - 1);
            }
        }

        return admitted;
    }

    public static string CompanionJson(IReadOnlyList<EngineeringSourceFile> files) =>
        JsonSerializer.Serialize(files.Select(f => new { f.Path, f.Sha256, f.Content }));

    /// <summary>
    /// Validates one answer. An optional implementationEvidence item that names an unknown criterion, or whose quote is
    /// not in the file, is left out and only counted: it can support nothing. Everything else rejects the whole answer.
    /// </summary>
    public static QaFileAssessment Parse(string? raw, ImplementationPlan plan, EngineeringSourceFile file,
        IReadOnlyList<EngineeringSourceFile> companions, Action<string>? rejected = null, Action<int>? evidenceLeftOut = null)
    {
        DomainException Reject(string category)
        {
            rejected?.Invoke(category);
            return new DomainException(ErrorCode.ModelOutputRejected);
        }

        string Text(string? value, int min, int max) =>
            ImplementationOutline.IsText(value, min, max) ? value!.Trim() : throw Reject("QA_TEXT");

        static bool IsExcerpt(string? value) =>
            value is { Length: >= 8 and <= 240 } && !string.IsNullOrWhiteSpace(value) &&
            !value.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));

        static bool Excerpt(string? value, string source) =>
            IsExcerpt(value) && source.Contains(value!, StringComparison.Ordinal);

        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 18000)
        {
            throw Reject("QA_SIZE");
        }

        try
        {
            var result = JsonSerializer.Deserialize<WireAssessment>(raw, Options);
            if (result is null || result.Findings is null || result.Findings.Count > 6 ||
                result.ManualChecks is null || result.ManualChecks.Count is < 1 or > 6 ||
                result.ImplementationEvidence is { Count: > 4 } || result.CrossFileObservations is { Count: > 3 })
            {
                throw Reject("QA_SHAPE");
            }

            var criteria = Criteria(plan).ToDictionary(c => c.Id, StringComparer.Ordinal);
            var findings = new List<QaFinding>();
            foreach (var finding in result.Findings)
            {
                if (finding is null || finding.Severity is not ("Critical" or "Major" or "Minor"))
                {
                    throw Reject("QA_SEVERITY");
                }

                // The approved plan owns a linked criterion's text; the model's copy of it is never used.
                var requirement = finding.CriterionId is null ? Text(finding.Requirement, 8, 260)
                    : criteria.TryGetValue(finding.CriterionId, out var criterion) ? criterion.Requirement
                    : throw Reject("QA_CRITERION");

                // Blocking hypotheses must be grounded. Uncertain omissions belong in manualChecks, not repair targets.
                if ((finding.SourceExcerpt is not null || finding.Severity is "Critical" or "Major") &&
                    !Excerpt(finding.SourceExcerpt, file.Content))
                {
                    throw Reject("QA_PRIMARY_EVIDENCE");
                }

                findings.Add(finding with
                {
                    Requirement = requirement,
                    Evidence = Text(finding.Evidence, 12, 500),
                    Recommendation = Text(finding.Recommendation, 12, 500),
                });
            }

            var leftOut = 0;
            var positive = new List<QaImplementationEvidence>();
            foreach (var item in result.ImplementationEvidence ?? [])
            {
                if (item is null || item.CriterionId is null || !IsExcerpt(item.SourceExcerpt))
                {
                    throw Reject("QA_IMPLEMENTATION_EVIDENCE");
                }

                var explanation = Text(item.Explanation, 12, 240);
                if (!criteria.ContainsKey(item.CriterionId) || !Excerpt(item.SourceExcerpt, file.Content))
                {
                    leftOut++;
                    continue;
                }

                positive.Add(item with { Explanation = explanation });
            }

            var crossFile = new List<QaCrossFileObservation>();
            foreach (var item in result.CrossFileObservations ?? [])
            {
                if (item is null || item.CriterionId is null || !criteria.ContainsKey(item.CriterionId) || item.CausePath == file.Path ||
                    !companions.Any(f => f.Path == item.CausePath && Excerpt(item.CauseExcerpt, f.Content)))
                {
                    throw Reject("QA_COMPANION_EVIDENCE");
                }

                crossFile.Add(item with { Explanation = Text(item.Explanation, 12, 240) });
            }

            var assessment = new QaFileAssessment(Text(result.Summary, 16, 1600), findings.AsReadOnly(),
                result.ManualChecks.Select(check => Text(check, 12, 350)).ToArray(),
                positive.DistinctBy(item => (item.CriterionId, item.SourceExcerpt)).ToArray(),
                crossFile.DistinctBy(item => (item.CriterionId, item.CausePath, item.CauseExcerpt)).ToArray());
            if (leftOut > 0)
            {
                evidenceLeftOut?.Invoke(leftOut);
            }

            return assessment;
        }
        catch (JsonException)
        {
            throw Reject("QA_JSON_SCHEMA");
        }
    }

    public static string WireJson(QaFileAssessment assessment) => JsonSerializer.Serialize(new WireAssessment(
        assessment.Summary, assessment.Findings, assessment.ManualChecks, assessment.ImplementationEvidence, assessment.CrossFileObservations));

    private sealed record WireAssessment(string Summary, IReadOnlyList<QaFinding> Findings, IReadOnlyList<string> ManualChecks,
        IReadOnlyList<QaImplementationEvidence>? ImplementationEvidence, IReadOnlyList<QaCrossFileObservation>? CrossFileObservations);
}
