using CodingAssistant.Domain.Review;

namespace CodingAssistant.Domain.Tests;

public sealed class IssueDispositionPolicyTests
{
    private static EngineeringIssue Issue(string origin, string severity, string category) =>
        new("issue-1",
            new EngineeringFinding(origin, "index.html", "sha", severity, category, 1, "requirement", "evidence",
                "recommendation", null, null, null),
            [new EngineeringFindingReference("review-1", "index.html", 0, "sha", "lease-1", "response-1", true, true)]);

    private static IssueDispositionRequest Request(string rationale = "Reviewed: the layering is acceptable for this slice.",
        string ownerId = "owner") =>
        new(rationale, ownerId);

    [Theory]
    [InlineData("LeadSoftwareEngineer", "Minor", "Architecture")]
    [InlineData("LeadSoftwareEngineer", "Advisory", "Maintainability")]
    public void Static_architecture_or_maintainability_finding_is_eligible_for_owner_disposition(
        string origin, string severity, string category)
    {
        var decision = IssueDispositionPolicy.Evaluate(Issue(origin, severity, category), Request());

        Assert.True(decision.Eligible);
        Assert.Null(decision.Refusal);
    }

    [Theory]
    [InlineData("Correctness")]
    [InlineData("Security")]
    [InlineData("Performance")]
    [InlineData("Testability")]
    public void Non_static_lead_finding_is_refused_and_stays_awaiting_verification(string category)
    {
        var decision = IssueDispositionPolicy.Evaluate(Issue("LeadSoftwareEngineer", "Minor", category), Request());

        Assert.False(decision.Eligible);
        Assert.Equal("NOT_STATIC", decision.Refusal);
    }

    [Fact]
    public void QA_acceptance_finding_is_refused_even_at_minor_severity()
    {
        var decision = IssueDispositionPolicy.Evaluate(Issue("QaEngineer", "Minor", "Acceptance"), Request());

        Assert.False(decision.Eligible);
        Assert.Equal("NOT_STATIC", decision.Refusal);
    }

    [Theory]
    [InlineData("Critical")]
    [InlineData("Major")]
    public void Critical_or_major_architecture_finding_is_refused(string severity)
    {
        var decision = IssueDispositionPolicy.Evaluate(Issue("LeadSoftwareEngineer", severity, "Architecture"), Request());

        Assert.False(decision.Eligible);
        Assert.Equal("SEVERITY_NOT_DISPOSITIONABLE", decision.Refusal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_rationale_is_refused(string rationale)
    {
        var decision = IssueDispositionPolicy.Evaluate(Issue("LeadSoftwareEngineer", "Minor", "Architecture"),
            Request(rationale));

        Assert.False(decision.Eligible);
        Assert.Equal("RATIONALE_REQUIRED", decision.Refusal);
    }

    [Fact]
    public void Rationale_at_the_length_limit_is_accepted()
    {
        var rationale = new string('r', IssueDispositionPolicy.MaxRationaleLength);

        var decision = IssueDispositionPolicy.Evaluate(Issue("LeadSoftwareEngineer", "Minor", "Architecture"),
            Request(rationale));

        Assert.True(decision.Eligible);
    }

    [Fact]
    public void Rationale_one_character_over_the_length_limit_is_refused()
    {
        var rationale = new string('r', IssueDispositionPolicy.MaxRationaleLength + 1);

        var decision = IssueDispositionPolicy.Evaluate(Issue("LeadSoftwareEngineer", "Minor", "Architecture"),
            Request(rationale));

        Assert.False(decision.Eligible);
        Assert.Equal("RATIONALE_REQUIRED", decision.Refusal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Disposition_without_an_owner_identity_is_refused(string ownerId)
    {
        var decision = IssueDispositionPolicy.Evaluate(Issue("LeadSoftwareEngineer", "Minor", "Architecture"),
            Request(ownerId: ownerId));

        Assert.False(decision.Eligible);
        Assert.Equal("OWNER_REQUIRED", decision.Refusal);
    }
}
