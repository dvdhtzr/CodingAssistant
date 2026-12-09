using System.Text.RegularExpressions;
using CodingAssistant.Domain.Planning;

namespace CodingAssistant.Domain.Engineering;

/// <summary>
/// Opt-in source-only quality policy. These conservative lexical and context checks are not JavaScript
/// parsing, security isolation, semantic preservation, behavioral verification or write authority.
/// </summary>
public static class EngineeringSourceQuality
{
    public const string PlanMarker = "Source quality: static-web-v1";
    public const int TotalPriorCharacters = 14000;
    public const int PerFilePriorCharacters = 12000;
    public const string Guidance =
        " APPROVED SOURCE QUALITY v1: Implement actual complete behavior for the assigned task and preserve all earlier criteria. " +
        "Use explicit operations, not eval or Function identifiers in JavaScript. Do not replace an existing file from truncated context. " +
        "Do not substitute placeholders for working implementation. Return every necessary complete replacement within the existing limits; " +
        "source checks are not behavioral verification.";

    // Deliberately conservative: disallow these literal identifiers even in comments and strings.
    // This is not a security boundary and does not recognize every computed or escaped spelling.
    private static readonly Regex DynamicIdentifiers = new(
        @"(?<![\p{L}\p{N}_$])(?:eval|Function)(?![\p{L}\p{N}_$])",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

    public static bool Enabled(ImplementationOutline outline, bool staticWeb) =>
        staticWeb && outline.TestStrategy.Contains(PlanMarker, StringComparer.Ordinal);

    public static string? InitialRejection(ImplementationOutline outline, string taskId, bool staticWeb,
        IReadOnlyList<EngineeringSourceFile> existing, EngineeringChangeSet changes)
    {
        var taskRejection = TaskSourceContract.Rejection(outline, taskId, staticWeb, existing, changes);
        if (taskRejection is not null || !Enabled(outline, staticWeb))
        {
            return taskRejection;
        }

        var remaining = TotalPriorCharacters;
        foreach (var file in existing.OrderBy(file => file.Path.Equals("index.html", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase))
        {
            var included = Math.Min(file.Content.Length, Math.Min(remaining, PerFilePriorCharacters));
            remaining -= included;
            if (included != file.Content.Length && changes.Files.Any(change =>
                change.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase) && change.Content != file.Content))
            {
                return TaskSourceContract.RejectionCategory + ": Do not rewrite prior source from an incomplete context. Preserve that file.";
            }
        }

        return ProjectedRejection(existing, changes);
    }

    /// <summary>Check completed-task obligations on the entire exact repaired projection. For staged work
    /// call only on the combined final projection, not on a partially staged cross-file interface.</summary>
    public static string? RepairRejection(ImplementationOutline outline, bool staticWeb,
        IReadOnlyList<EngineeringSourceFile> existing, EngineeringChangeSet changes)
    {
        if (!Enabled(outline, staticWeb))
        {
            return null;
        }

        if (StaticWebTaskAssetContract.Enabled(outline) && !StaticWebTaskAssetContract.Accepts(existing, changes))
        {
            return StaticWebTaskAssetContract.Correction;
        }

        return TaskSourceContract.Rejection(outline, outline.Tasks[^1].Id, staticWeb, existing, changes) ??
            ProjectedRejection(existing, changes);
    }

    private static string? ProjectedRejection(IReadOnlyList<EngineeringSourceFile> existing, EngineeringChangeSet changes)
    {
        var projected = new Dictionary<string, EngineeringFileChange>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in existing)
        {
            if (!projected.TryAdd(file.Path, new EngineeringFileChange(file.Path, file.Purpose, file.Content)))
            {
                return TaskSourceContract.RejectionCategory + ": Prior paths must be unambiguous.";
            }
        }

        foreach (var file in changes.Files)
        {
            projected[file.Path] = file;
        }

        if (!CompleteSourceGuard.Accepts(new EngineeringChangeSet("Complete projected source", projected.Values.ToArray(), [])))
        {
            return CompleteSourceGuard.Correction;
        }

        try
        {
            if (projected.Values.Any(file => file.Path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) &&
                DynamicIdentifiers.IsMatch(file.Content)))
            {
                return TaskSourceContract.RejectionCategory + ": Use explicit operations; JavaScript must not contain eval or Function identifiers.";
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return TaskSourceContract.RejectionCategory + ": Supply source within deterministic quality inspection bounds.";
        }

        return null;
    }
}
