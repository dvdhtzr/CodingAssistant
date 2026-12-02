using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

/// <summary>Pure pre-save guard for replacing existing source within an exact repair scope.
/// The caller must separately establish durable owner authorization, current lineage and inference provenance.
/// </summary>
public static class ScopedRepair
{
    public static EngineeringChangeSet Validate(IReadOnlyList<EngineeringSourceFile> source,
        string expectedSourceSha256, IReadOnlyList<string> authorizedPaths, EngineeringChangeSet changes)
    {
        if (source.Count is < 1 or > EngineeringLimits.MaxDistinctFiles ||
            source.Any(f => !SourceRules.IsSafePath(f.Path) || Sha256Hex.Of(f.Content).Value != f.Sha256) ||
            source.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != source.Count ||
            SourceFingerprints.Of(source) != expectedSourceSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var existing = source.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var scope = authorizedPaths.ToHashSet(StringComparer.Ordinal);
        if (scope.Count is < 1 or > EngineeringLimits.MaxDistinctFiles || scope.Count != authorizedPaths.Count ||
            scope.Any(path => !existing.ContainsKey(path) || ChangeSetRules.IsReserved(path)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var safe = ChangeSetRules.Validate(changes);
        if (safe.Files.Any(f => !scope.Contains(f.Path) || existing[f.Path].Content == f.Content))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        var replacements = safe.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        if (source.Sum(f => (long)(replacements.TryGetValue(f.Path, out var replacement)
                ? replacement.Content.Length : f.Content.Length)) > EngineeringLimits.MaxTotalCharacters)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        return safe;
    }
}
