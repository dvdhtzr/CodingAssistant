namespace CodingAssistant.Domain.Knowledge;

/// <summary>
/// One approved documentation source, described well enough to be chosen between. Everything here was
/// fixed when the owner approved the passage: nothing is read again, and no field comes from a caller
/// who could widen it.
/// </summary>
public sealed record DocumentationCandidate(string SourceId, int Version, string ApprovalSha256, string Title,
    DocumentationReference Reference, DocumentationLanguage Language, DocumentationAuthority Authority,
    DocumentationStability Stability, IReadOnlyList<KnowledgePurpose> Purposes,
    DocumentationFramework? Framework = null, string? FrameworkVersion = null);

/// <summary>A chosen source, and whether it describes the exact version the project targets.</summary>
public sealed record DocumentationChoice(DocumentationCandidate Candidate, bool ExactVersion);

/// <summary>
/// A source that was not chosen, and the one reason it was not. A skipped source is recorded rather
/// than dropped, because an agent grounded in less than the owner approved is a fact about the run.
/// </summary>
public sealed record DocumentationSkip(string SourceId, string Reason);

/// <summary>What one selection chose, for one language version and one role purpose.</summary>
public sealed record DocumentationSelectionResult(DocumentationLanguage Language, string Version,
    KnowledgePurpose Purpose, IReadOnlyList<DocumentationChoice> Chosen, IReadOnlyList<DocumentationSkip> Skipped)
{
    /// <summary>True when the project proceeds with no documentation at all behind this purpose.</summary>
    public bool Empty => Chosen.Count == 0;

    /// <summary>True when something was chosen but none of it describes the version being targeted.</summary>
    public bool NearestOnly => Chosen.Count > 0 && Chosen.All(choice => !choice.ExactVersion);
}

/// <summary>
/// Which approved documentation an assignment may be grounded in, decided by rule and not by a model.
/// Selection never fetches, never widens a profile and never promotes an authority: it orders what the
/// owner has already approved, refuses what does not describe the version in hand, and records why.
/// </summary>
public static class DocumentationSelection
{
    /// <summary>Reasons a source was not chosen. Fixed strings, because evidence records them.</summary>
    public const string OtherLanguage = "other-language";

    public const string NotThisPurpose = "not-this-purpose";

    public const string Unstable = "unstable";

    public const string NewerThanTarget = "newer-than-target";

    public const string Inadmissible = "inadmissible-authority";

    public const string OtherFramework = "other-framework";

    public const string OverBudget = "over-budget";

    /// <summary>
    /// The sources to ground one purpose in, strongest and most exactly versioned first.
    /// <paramref name="limit"/> is the caller's own ceiling, which is never above what one retrieval
    /// may select. A candidate describing a version newer than the project's is refused outright: it
    /// describes behaviour the project does not have. An older one may stand in, and is marked as
    /// standing in, so the packet can say so.
    /// </summary>
    public static DocumentationSelectionResult Select(DocumentationLanguage language, string? version,
        KnowledgePurpose purpose, IReadOnlyList<DocumentationCandidate> candidates, int limit,
        DocumentationFramework? framework = null, string? frameworkVersion = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if ((framework is null) != (frameworkVersion is null))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (framework is not null)
        {
            new ProjectFrameworkTarget(framework.Value, frameworkVersion!).Require();
            if (language != ProjectFrameworkTarget.LanguageFor(framework.Value))
                throw new DomainException(ErrorCode.InvalidInput);
        }

        var target = DocumentationVersion.Require(language, version);
        if (!Enum.IsDefined(purpose) || limit is < 1 or > MaximumSelected ||
            candidates.Select(candidate => candidate.SourceId).Distinct(StringComparer.Ordinal).Count() !=
            candidates.Count)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var skipped = new List<DocumentationSkip>();
        var eligible = new List<DocumentationChoice>();
        foreach (var candidate in candidates.OrderBy(candidate => candidate.SourceId, StringComparer.Ordinal))
        {
            if (Refusal(candidate, language, target, purpose, framework, frameworkVersion) is { } reason)
            {
                skipped.Add(new DocumentationSkip(candidate.SourceId, reason));
                continue;
            }

            eligible.Add(new DocumentationChoice(candidate,
                candidate.Framework is not null ||
                DocumentationVersion.Compare(language, candidate.Reference.DocumentVersion, target) == 0));
        }

        var ordered = eligible
            .OrderByDescending(choice => choice.ExactVersion)
            .ThenBy(choice => DocumentationTrust.Rank(choice.Candidate.Authority))
            .ThenByDescending(choice => choice.Candidate.Reference.DocumentVersion,
                Comparer<string>.Create((left, right) => DocumentationVersion.Compare(language, left, right)))
            .ThenBy(choice => choice.Candidate.SourceId, StringComparer.Ordinal)
            .ToArray();
        skipped.AddRange(ordered.Skip(limit)
            .Select(choice => new DocumentationSkip(choice.Candidate.SourceId, OverBudget)));
        return new DocumentationSelectionResult(language, target, purpose, [.. ordered.Take(limit)],
            [.. skipped.OrderBy(skip => skip.SourceId, StringComparer.Ordinal)]);
    }

    /// <summary>The most a single selection may put behind one purpose, whatever the caller asks for.</summary>
    public const int MaximumSelected = 16;

    /// <summary>The one reason this candidate cannot be chosen, or null when it can.</summary>
    private static string? Refusal(DocumentationCandidate candidate, DocumentationLanguage language, string target,
        KnowledgePurpose purpose, DocumentationFramework? framework, string? frameworkVersion)
    {
        if (candidate.Language != language)
        {
            return OtherLanguage;
        }

        if ((framework is null && candidate.Framework is not null) ||
            (framework is not null &&
                (candidate.Framework != framework || candidate.FrameworkVersion != frameworkVersion)))
        {
            return OtherFramework;
        }

        if (!DocumentationTrust.IsAdmissible(candidate.Authority))
        {
            return Inadmissible;
        }

        // The purposes are the owner's own choice at approval. Selection narrows them; it never adds one.
        if (!candidate.Purposes.Contains(purpose))
        {
            return NotThisPurpose;
        }

        // Unreleased behaviour is never selected by rule. The owner may approve it as a source; putting
        // it behind an assignment is a decision this cannot make for them.
        if (candidate.Stability != DocumentationStability.Stable)
        {
            return Unstable;
        }

        if (candidate.Framework is null &&
            (!DocumentationVersion.IsValid(language, candidate.Reference.DocumentVersion) ||
            DocumentationVersion.Compare(language, candidate.Reference.DocumentVersion, target) > 0)
            )
        {
            return NewerThanTarget;
        }

        return null;
    }
}
