namespace CodingAssistant.Domain.Engineering;

/// <summary>One saved source file of an engineering run or repository import (v1 <c>EngineeringSourceFile</c>).</summary>
public sealed record EngineeringSourceFile(
    string Path,
    string Purpose,
    string Content,
    string Sha256,
    string LastWorkItemId,
    string UpdatedUtc);

/// <summary>Source bounds shared by engineering runs and the Code Atlas (v1 <c>EngineeringRunStore</c>).</summary>
public static class EngineeringLimits
{
    /// <summary>The most distinct files one engineering run may hold.</summary>
    public const int MaxDistinctFiles = 12;

    /// <summary>The longest source file, in characters (v1 <c>ProjectDraftStore.MaxFileCharacters</c>).</summary>
    public const int MaxFileCharacters = 16000;

    /// <summary>The most characters all of one run's files may hold together.</summary>
    public const int MaxTotalCharacters = 120000;
}

/// <summary>The source fingerprint independent review uses (v1 <c>QaReviewStore.Fingerprint</c>).</summary>
public static class SourceFingerprints
{
    /// <summary>SHA-256 of "path\tfile hash" lines ordered by path ignoring case; 1-12 files, else BUILD_NOT_COMPLETE.</summary>
    public static string Of(IReadOnlyList<EngineeringSourceFile> files) =>
        files.Count is >= 1 and <= EngineeringLimits.MaxDistinctFiles
            ? Primitives.Sha256Hex.Of(string.Join("\n", files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .Select(f => f.Path + "\t" + f.Sha256))).Value
            : throw new DomainException(ErrorCode.BuildNotComplete);

    /// <summary>The same hash for any file set, including none (the run's source at a given moment).</summary>
    public static string OfAny(IReadOnlyList<EngineeringSourceFile> files) =>
        Primitives.Sha256Hex.Of(string.Join("\n", files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Select(f => f.Path + "\t" + f.Sha256))).Value;
}
