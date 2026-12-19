using CodingAssistant.Domain;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Domain.Tests;

public sealed class IssueDispositionStateTests
{
    private static EngineeringFindingReference Reference(string reviewId, int index) =>
        new(reviewId, "index.html", index, "sha", "lease-1", "response-1", true, true);

    private static EngineeringIssue Issue(string id, params EngineeringFindingReference[] references) =>
        new(id,
            new EngineeringFinding("LeadSoftwareEngineer", "index.html", "sha", "Minor", "Architecture", 1,
                "requirement", "evidence", "recommendation", null, null, null),
            references);

    private static EngineeringIssue Issue(string id) => Issue(id, Reference("review-1", 0));

    private static IssueDispositionRecord Record(EngineeringIssue issue, int revision, string decision) =>
        new(issue.Id, revision, decision, "Reviewed for this slice.", "owner",
            IssueDispositionState.ReferencesDigest(issue));

    [Fact]
    public void Dispose_recorded_against_the_current_references_derives_dispositioned()
    {
        var issue = Issue("issue-1");

        Assert.Equal("Dispositioned", IssueDispositionState.Derive(issue, [Record(issue, 1, "Dispose")]));
    }

    [Fact]
    public void Issue_with_no_disposition_history_derives_open()
    {
        Assert.Equal("Open", IssueDispositionState.Derive(Issue("issue-1"), []));
    }

    [Fact]
    public void Reopen_after_dispose_derives_open_and_keeps_both_rows_in_history()
    {
        var issue = Issue("issue-1");
        var history = new[] { Record(issue, 1, "Dispose"), Record(issue, 2, "Reopen") };

        Assert.Equal("Open", IssueDispositionState.Derive(issue, history));
        Assert.Equal(2, history.Length);
    }

    [Fact]
    public void Latest_revision_wins_when_an_issue_is_disposed_reopened_and_disposed_again()
    {
        var issue = Issue("issue-1");
        var history = new[] { Record(issue, 1, "Dispose"), Record(issue, 2, "Reopen"), Record(issue, 3, "Dispose") };

        Assert.Equal("Dispositioned", IssueDispositionState.Derive(issue, history));
    }

    [Fact]
    public void Disposition_no_longer_applies_when_a_new_review_adds_a_reference()
    {
        var original = Issue("issue-1");
        var history = new[] { Record(original, 1, "Dispose") };
        var withNewReview = Issue("issue-1", Reference("review-1", 0), Reference("review-2", 0));

        Assert.Equal("Open", IssueDispositionState.Derive(withNewReview, history));
    }

    [Fact]
    public void Reference_order_does_not_change_the_digest_so_the_disposition_still_applies()
    {
        var forward = Issue("issue-1", Reference("review-1", 0), Reference("review-2", 0));
        var reversed = Issue("issue-1", Reference("review-2", 0), Reference("review-1", 0));
        var history = new[] { Record(forward, 1, "Dispose") };

        Assert.Equal("Dispositioned", IssueDispositionState.Derive(reversed, history));
    }

    [Fact]
    public void Disposition_recorded_for_a_different_issue_does_not_apply()
    {
        var issue = Issue("issue-1");
        var other = Issue("issue-2");

        Assert.Equal("Open", IssueDispositionState.Derive(issue, [Record(other, 1, "Dispose")]));
    }

    [Fact]
    public void First_revision_is_one_for_an_empty_history_when_the_caller_expects_zero()
    {
        Assert.Equal(1, IssueDispositionLedger.NextRevision([], 0));
    }

    [Fact]
    public void Write_with_an_expected_revision_behind_the_latest_is_refused_as_stale()
    {
        var issue = Issue("issue-1");
        var history = new[] { Record(issue, 1, "Dispose"), Record(issue, 2, "Reopen") };

        var error = Assert.Throws<DomainException>(() => IssueDispositionLedger.NextRevision(history, 1));

        Assert.Equal(ErrorCode.StaleRevision.Code, error.Message);
    }

    [Fact]
    public void Write_with_an_expected_revision_of_zero_against_existing_history_is_refused_as_stale()
    {
        var issue = Issue("issue-1");

        Assert.Throws<DomainException>(() => IssueDispositionLedger.NextRevision([Record(issue, 1, "Dispose")], 0));
    }
}
