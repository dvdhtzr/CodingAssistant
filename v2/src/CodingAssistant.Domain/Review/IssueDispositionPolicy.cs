using CodingAssistant.Domain.Agents;

namespace CodingAssistant.Domain.Review;

/// <summary>An owner's request to disposition one shared engineering issue.</summary>
public sealed record IssueDispositionRequest(string Rationale, string OwnerId);

/// <summary>The deterministic outcome of an owner disposition request. Refusal is a stable code when not eligible.</summary>
public sealed record IssueDispositionDecision(bool Eligible, string? Refusal);

/// <summary>
/// Decides whether an owner may disposition an issue (AET-4, D1). Only a static architecture or maintainability
/// finding raised by the Lead Software Engineer, at Minor or Advisory severity, is eligible. Everything else stays
/// awaiting qualified verification. Model output has no input to this decision.
/// </summary>
public static class IssueDispositionPolicy
{
    public const int MaxRationaleLength = 1600;

    public static IssueDispositionDecision Evaluate(EngineeringIssue issue, IssueDispositionRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.OwnerId))
        {
            return Refuse("OWNER_REQUIRED");
        }

        if (string.IsNullOrWhiteSpace(request.Rationale) || request.Rationale.Length > MaxRationaleLength)
        {
            return Refuse("RATIONALE_REQUIRED");
        }

        var finding = issue.Finding;
        var isStaticLeadFinding = finding.Origin == AgentRole.LeadSoftwareEngineer.ToString() &&
            (finding.Category is "Architecture" or "Maintainability");
        if (!isStaticLeadFinding)
        {
            return Refuse("NOT_STATIC");
        }

        if (finding.Severity is "Critical" or "Major")
        {
            return Refuse("SEVERITY_NOT_DISPOSITIONABLE");
        }

        return new IssueDispositionDecision(true, null);
    }

    private static IssueDispositionDecision Refuse(string code) => new(false, code);
}
