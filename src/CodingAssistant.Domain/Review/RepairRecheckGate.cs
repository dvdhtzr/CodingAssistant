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

    /// <summary>
    /// The one gate for an ordinary recheck. The handler that asks the model and the store that saves the result
    /// both use it, so they cannot disagree about a finding.
    /// </summary>
    public static string Evaluate(EngineeringFinding finding, string? ownerClassification,
        IReadOnlyList<EngineeringSourceFile> repairedFiles, IReadOnlyList<string> authorizedPaths) =>
        SettledByOwner(ownerClassification) ? OwnerRejected : Evaluate(finding, repairedFiles, authorizedPaths);

    /// <summary>The verdict that belongs to a gate, or null when a model has to give one.</summary>
    public static string? FixedVerdict(string gate) => gate switch
    {
        Passed => null,
        OutOfScope => "NotChecked",
        OwnerRejected => "RejectedByOwner",
        _ => "NotAddressed",
    };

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
