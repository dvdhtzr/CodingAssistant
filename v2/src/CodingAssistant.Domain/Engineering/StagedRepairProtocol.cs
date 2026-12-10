using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

/// <summary>Versioned, owner-opt-in, in-memory staging of two or three existing static-web files.</summary>
public static class StagedRepairProtocol
{
    public const string Version = "static-web-staged-repair-v1";
    public const int MaxProjectedCharacters = 48000;

    public static string[] OrderedPaths(IEnumerable<string> paths) => paths
        .OrderBy(path => path == "index.html" ? 0 : 1).ThenBy(path => path, StringComparer.Ordinal).ToArray();

    public static string WorkItem(string proposalId, int ordinal)
    {
        if (!HexId.IsValid(proposalId) || ordinal is < 1 or > 3)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return EngineeringRunState.RepairWorkPrefix + proposalId + ":" + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public static void RequireEligible(IReadOnlyList<EngineeringSourceFile> source, IReadOnlyList<string> paths, bool staticWeb)
    {
        if (!staticWeb || paths.Count is < 2 or > 3 || paths.Distinct(StringComparer.Ordinal).Count() != paths.Count ||
            paths.Any(path => !SourceRules.IsSafePath(path) || ChangeSetRules.IsReserved(path) ||
                !source.Any(file => file.Path == path)) ||
            source.Count is < 2 or > EngineeringLimits.MaxDistinctFiles ||
            source.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != source.Count ||
            source.Any(file => !SourceRules.IsSafePath(file.Path) || ChangeSetRules.IsReserved(file.Path) ||
                Sha256Hex.Of(file.Content).Value != file.Sha256 ||
                Path.GetExtension(file.Path) is not (".html" or ".js" or ".css" or ".json")) ||
            !source.Any(file => file.Path == "index.html") || !source.Any(file => file.Path == "app.js") ||
            source.Sum(file => (long)file.Content.Length) > MaxProjectedCharacters)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }

    /// <summary>Validate and project one exact changed file. The projection is not a saved revision.</summary>
    public static (EngineeringChangeSet Changes, EngineeringSourceFile[] Projected) Project(
        IReadOnlyList<EngineeringSourceFile> source, string path, EngineeringChangeSet changes)
    {
        var safe = ScopedRepair.Validate(source, SourceFingerprints.Of(source), [path], changes);
        if (safe.Files.Count != 1 || !CompleteSourceGuard.Accepts(safe))
        {
            throw new DomainException(ErrorCode.StaticValidationFailed);
        }

        var change = safe.Files[0];
        var projected = source.Select(file => file.Path == path ? file with
        {
            Purpose = change.Purpose,
            Content = change.Content,
            Sha256 = Sha256Hex.Of(change.Content).Value,
        } : file).ToArray();
        if (projected.Sum(file => (long)file.Content.Length) > MaxProjectedCharacters)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        return (safe, projected);
    }

    public static void RequireComplete(IReadOnlyList<EngineeringSourceFile> original, IReadOnlyList<EngineeringFileChange> replacements)
    {
        var combined = new EngineeringChangeSet("Complete staged repair", replacements, []);
        var byPath = replacements.ToDictionary(file => file.Path, StringComparer.Ordinal);
        var complete = new EngineeringChangeSet("Complete projected source", original.Select(file =>
            byPath.TryGetValue(file.Path, out var replacement) ? replacement : new EngineeringFileChange(file.Path, file.Purpose, file.Content)).ToArray(), []);
        if (!CompleteSourceGuard.Accepts(complete) || !StaticWebTaskAssetContract.Accepts(original, combined))
        {
            throw new DomainException(ErrorCode.StaticValidationFailed);
        }
    }

    // For this version, the provenance change hash binds the normalized complete replacement, not model commentary.
    public static string ChangeDigest(EngineeringFileChange file) => CanonicalJson.Hash(new { protocol = Version, file }).Value;
}

public sealed record StagedRepairReply(string Path, EngineeringChangeSet Changes, string ResponseSha256);

public sealed record StagedRepairEvidence(StagedRepairReply Reply, AcceptedInference Lease);
