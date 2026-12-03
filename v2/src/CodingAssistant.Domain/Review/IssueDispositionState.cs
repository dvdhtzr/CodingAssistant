using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Review;

/// <summary>One append-only owner disposition or reopen for a shared issue. ReferencesSha256 binds it to the exact references.</summary>
public sealed record IssueDispositionRecord(string IssueId, int Revision, string Decision, string Rationale,
    string OwnerId, string ReferencesSha256);

/// <summary>
/// Derives an issue's state from its owner disposition history. Only the latest revision for the issue counts, and
/// only when it is a Dispose whose digest still matches the issue's current references. Recheck verdicts and repair
/// results are not inputs, so they never close an issue on their own.
/// </summary>
public static class IssueDispositionState
{
    public static string Derive(EngineeringIssue issue, IReadOnlyList<IssueDispositionRecord> history)
    {
        var latest = history.Where(r => r.IssueId == issue.Id).OrderByDescending(r => r.Revision).FirstOrDefault();
        if (latest is null || latest.Decision != "Dispose")
        {
            return "Open";
        }

        return latest.ReferencesSha256 == ReferencesDigest(issue) ? "Dispositioned" : "Open";
    }

    /// <summary>Order-independent digest of the issue's references, so a new review or finding changes it.</summary>
    public static string ReferencesDigest(EngineeringIssue issue) =>
        CanonicalJson.Hash(issue.References
            .OrderBy(r => r.ReviewId, StringComparer.Ordinal)
            .ThenBy(r => r.Path, StringComparer.Ordinal)
            .ThenBy(r => r.FindingIndex)
            .ThenBy(r => r.ResponseSha256, StringComparer.Ordinal)
            .ThenBy(r => r.LeaseId, StringComparer.Ordinal)
            .Select(r => new { r.ReviewId, r.Path, r.FindingIndex, r.ResponseSha256, r.LeaseId })
            .ToArray()).Value;
}

/// <summary>Revision control for the append-only disposition ledger. A write must name the latest revision it saw.</summary>
public static class IssueDispositionLedger
{
    public static int NextRevision(IReadOnlyList<IssueDispositionRecord> history, int expectedRevision)
    {
        var current = history.Count == 0 ? 0 : history.Max(r => r.Revision);
        if (expectedRevision != current)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        return current + 1;
    }
}
