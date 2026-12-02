using System.Text.Json;
using System.Text.Json.Serialization;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Review;

public sealed record LeadFinding(string Severity, string Category, string Path, int Line, string Evidence,
    string Impact, string Resolution, string Verification);

/// <summary>Independent static assessment, never a runtime verification or write authorization.</summary>
public sealed record LeadFileAssessment(string Disposition, string Summary, IReadOnlyList<LeadFinding> Findings)
{
    public bool Verified => false;
}

public static class LeadReviewContract
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8,
    };

    /// <summary>Reject invalid scope and require every finding to cite an exact line of the assigned file.
    /// The callback receives only a bounded host category and an already range-checked line.</summary>
    public static LeadFileAssessment Parse(string? raw, EngineeringSourceFile file, Action<string, int?>? rejected = null)
    {
        DomainException Reject(string category, int? line = null)
        {
            rejected?.Invoke(category, line);
            return new DomainException(ErrorCode.ModelOutputRejected);
        }

        string Bounded(string? value, int min, int max, string category)
        {
            var trimmed = value?.Trim();
            if (trimmed is null || trimmed.Length < min || trimmed.Length > max ||
                trimmed.Any(c => char.IsControl(c) && c is not ('\n' or '\t')))
            {
                throw Reject(category);
            }

            return trimmed;
        }

        if (!SourceRules.IsSafePath(file.Path) || file.Content.Length > EngineeringLimits.MaxFileCharacters ||
            Sha256Hex.Of(file.Content).Value != file.Sha256)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 18000)
        {
            throw Reject("REVIEW_SIZE");
        }

        try
        {
            // Parse the legacy response fields, never the derived Verified property.
            var result = JsonSerializer.Deserialize<WireAssessment>(raw, Options);
            if (result is null || result.Findings is null || result.Findings.Count > 6)
            {
                throw Reject("REVIEW_FINDINGS_SHAPE");
            }

            if (result.Disposition is not ("Approved" or "ApprovedWithRecommendations" or "ChangesRequested" or
                "ClarificationRequested" or "InsufficientEvidence"))
            {
                throw Reject("REVIEW_DISPOSITION");
            }

            var lines = file.Content.Split('\n');
            var findings = new List<LeadFinding>();
            foreach (var f in result.Findings)
            {
                if (f is null || f.Severity is not ("Critical" or "Major" or "Minor" or "Advisory") ||
                    f.Category is not ("Architecture" or "Security" or "Correctness" or "Maintainability" or "Performance" or "Testability"))
                {
                    throw Reject("REVIEW_FINDING_CLASSIFICATION");
                }

                if (f.Path != file.Path)
                {
                    throw Reject("REVIEW_PATH");
                }

                if (f.Line < 1 || f.Line > lines.Length)
                {
                    throw Reject("REVIEW_LINE_RANGE");
                }

                var evidence = Bounded(f.Evidence, 1, 500, "REVIEW_EVIDENCE_LENGTH");
                if (!lines[f.Line - 1].Contains(evidence, StringComparison.Ordinal))
                {
                    throw Reject("REVIEW_EVIDENCE_MISMATCH", f.Line);
                }

                findings.Add(f with
                {
                    Evidence = evidence,
                    Impact = Bounded(f.Impact, 8, 500, "REVIEW_IMPACT"),
                    Resolution = Bounded(f.Resolution, 8, 500, "REVIEW_RESOLUTION"),
                    Verification = Bounded(f.Verification, 8, 500, "REVIEW_VERIFICATION"),
                });
            }

            if ((result.Disposition == "Approved" && findings.Count != 0) ||
                (result.Disposition is "ApprovedWithRecommendations" or "ChangesRequested" && findings.Count == 0) ||
                (findings.Any(f => f.Severity is "Critical" or "Major") && result.Disposition != "ChangesRequested"))
            {
                throw Reject("REVIEW_DISPOSITION_CONFLICT");
            }

            return new LeadFileAssessment(result.Disposition, Bounded(result.Summary, 12, 1600, "REVIEW_SUMMARY"),
                findings.AsReadOnly());
        }
        catch (JsonException)
        {
            throw Reject("REVIEW_JSON_SCHEMA");
        }
    }

    private sealed record WireAssessment(string Disposition, string Summary, IReadOnlyList<LeadFinding> Findings);
}
