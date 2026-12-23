using CodingAssistant.Domain.Engineering;

namespace CodingAssistant.Domain.Review;

/// <summary>
/// Deterministic necessary condition for a repair recheck. A finding whose cited excerpt is still present in the repaired
/// file is not addressed, whatever a model later says. Only findings that pass this gate reach a model verdict.
/// </summary>
public static class RepairRecheckGate
{
    public const string ExcerptPresent = "ExcerptPresent";
    public const string Missing = "Missing";
    public const string Passed = "Passed";
    public const string OutOfScope = "OutOfScope";

    /// <summary>The owner classified this finding as something other than a defect, with a reason. It is handled.</summary>
    public const string OwnerRejected = "OwnerRejected";

    /// <summary>The one classification that asks for a source repair. Every other one is the owner's own answer.</summary>
    public const string Defect = "ImplementationDefect";

    /// <summary>True when the owner's saved classification already settles this finding, so no model is asked about it.</summary>
    public static bool SettledByOwner(string? classification) =>
        classification is not null && !string.Equals(classification, Defect, StringComparison.Ordinal);

    public static string Evaluate(EngineeringFinding finding, IReadOnlyList<EngineeringSourceFile> repairedFiles,
        IReadOnlyList<string> authorizedPaths)
    {
        if (!authorizedPaths.Contains(finding.Path, StringComparer.Ordinal))
        {
            return OutOfScope;
        }

        var file = repairedFiles.SingleOrDefault(f => string.Equals(f.Path, finding.Path, StringComparison.Ordinal));
        if (file is null)
        {
            return Missing;
        }

        var excerpt = finding.SourceExcerpt ?? finding.Evidence;
        return !string.IsNullOrWhiteSpace(excerpt) && file.Content.Contains(excerpt, StringComparison.Ordinal)
            ? ExcerptPresent
            : Passed;
    }
}
