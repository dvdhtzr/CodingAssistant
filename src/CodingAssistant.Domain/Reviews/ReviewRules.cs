using System.Globalization;
using CodingAssistant.Domain.Atlas;

namespace CodingAssistant.Domain.Reviews;

/// <summary>Where a review says something is: a named thing in a file of the snapshot under review.</summary>
public sealed record ReviewFinding(string Path, string Symbol);

/// <summary>Whether a claim about the snapshot holds.</summary>
public enum ReviewVerdict
{
    /// <summary>The source shows it.</summary>
    Supported = 0,

    /// <summary>The source shows otherwise.</summary>
    Contradicted = 1,

    /// <summary>The source neither shows nor refutes it. A real answer, not a way out of answering.</summary>
    Unresolved = 2,
}

/// <summary>One claim placed, and the file the reader was pointed at where it was placed by the source.</summary>
public sealed record ReviewClaimVerdict(string ClaimId, ReviewVerdict Verdict, string? Path);

/// <summary>Either the review as it will be saved, or the one problem that has to be fixed first.</summary>
public sealed record ReviewCheck(IReadOnlyList<ReviewFinding> Findings, IReadOnlyList<ReviewClaimVerdict> Verdicts,
    string? Problem);

/// <summary>
/// What a review of a saved snapshot has to satisfy to be saved at all. The rule that matters is that
/// every place a review names is a place that exists: the file is one of the snapshot's files and the
/// symbol occurs in that file's text. A review of code that is not there is not a weak review, it is a
/// statement about nothing, and the owner would have no way to tell the two apart afterwards.
///
/// Nothing here decides whether a finding is right. It decides only whether it is about this snapshot.
/// </summary>
public static class ReviewRules
{
    public const int MaxFindings = 12;
    public const int MaxClaims = 12;
    public const int MinRequest = 10;
    public const int MaxRequest = 2_000;
    public const int MinSummary = 10;
    public const int MaxSummary = 600;
    public const int MaxName = 120;

    public static ReviewCheck Check(IReadOnlyList<ReviewFinding> findings, IReadOnlyList<ReviewClaimVerdict> verdicts,
        IReadOnlyDictionary<string, GuideFile> files, IReadOnlyList<string> claimIds)
    {
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(verdicts);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(claimIds);
        if (findings.Count > MaxFindings)
        {
            return Refused(string.Create(CultureInfo.InvariantCulture, $"Report at most {MaxFindings} findings."));
        }

        for (var i = 0; i < findings.Count; i++)
        {
            if (Problem(findings[i], files) is { } problem)
            {
                return Refused(string.Create(CultureInfo.InvariantCulture, $"Finding {i + 1}: {problem}"));
            }
        }

        if (findings.Select(finding => finding.Path + "\u0000" + finding.Symbol).Distinct(StringComparer.Ordinal).Count()
            != findings.Count)
        {
            return Refused("The same place is reported twice.");
        }

        return Verdicts(verdicts, files, claimIds) ?? new ReviewCheck(findings, verdicts, null);
    }

    private static ReviewCheck Refused(string problem) => new([], [], problem);

    private static string? Problem(ReviewFinding finding, IReadOnlyDictionary<string, GuideFile> files)
    {
        if (!Named(finding.Path) || !Named(finding.Symbol))
        {
            return "Give the file and the name of the thing in it.";
        }

        if (!files.TryGetValue(finding.Path, out var file))
        {
            return "This file is not in the snapshot. Copy a path exactly from the list.";
        }

        // The symbol has to occur in the file it is reported against, not merely somewhere.
        return file.Content.Contains(finding.Symbol, StringComparison.Ordinal)
            ? null
            : "This name does not occur in that file.";
    }

    private static ReviewCheck? Verdicts(IReadOnlyList<ReviewClaimVerdict> verdicts,
        IReadOnlyDictionary<string, GuideFile> files, IReadOnlyList<string> claimIds)
    {
        if (verdicts.Count > MaxClaims)
        {
            return Refused(string.Create(CultureInfo.InvariantCulture, $"Place at most {MaxClaims} claims."));
        }

        if (verdicts.Select(verdict => verdict.ClaimId).Distinct(StringComparer.Ordinal).Count() != verdicts.Count)
        {
            return Refused("The same claim is placed twice.");
        }

        foreach (var verdict in verdicts)
        {
            if (!Named(verdict.ClaimId) || !claimIds.Contains(verdict.ClaimId, StringComparer.Ordinal))
            {
                return Refused("A claim was placed that was not asked about. Copy each id exactly.");
            }

            if (!Enum.IsDefined(verdict.Verdict))
            {
                return Refused("Place each claim as supported, contradicted or unresolved.");
            }

            // Supported or contradicted means the source says so, so it has to say where.
            if (verdict.Verdict != ReviewVerdict.Unresolved
                && (verdict.Path is not { } path || !files.ContainsKey(path)))
            {
                return Refused("Say which file of the snapshot shows it, or place the claim as unresolved.");
            }
        }

        return claimIds.Count != verdicts.Count ? Refused("Place every claim that was asked about.") : null;
    }

    private static bool Named(string? value) =>
        value is { Length: > 0 } && value.Length <= MaxName && value.Trim() == value;
}
