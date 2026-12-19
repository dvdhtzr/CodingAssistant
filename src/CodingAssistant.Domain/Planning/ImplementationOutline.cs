using System.Text.RegularExpressions;
using CodingAssistant.Domain.Engineering;

namespace CodingAssistant.Domain.Planning;

public sealed record ImplementationWorkItem(
    string Id,
    string Title,
    string Description,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string> AcceptanceCriteria);

/// <summary>
/// A bounded, structured Technical Lead plan (v1 <c>ImplementationPlanContract</c>). A plan is not
/// permission to write or run files; it carries no file paths or commands.
/// </summary>
public sealed partial record ImplementationOutline(
    string Summary,
    IReadOnlyList<ImplementationWorkItem> Tasks,
    IReadOnlyList<string> TestStrategy,
    IReadOnlyList<string> Risks)
{
    /// <summary>Returns a trimmed copy if the outline satisfies the v1 bounds; otherwise MODEL_OUTPUT_REJECTED.</summary>
    public static ImplementationOutline Validate(ImplementationOutline? outline)
    {
        if (outline is null || outline.Tasks is null || outline.Tasks.Count is < 1 or > 8 ||
            outline.TestStrategy is null || outline.TestStrategy.Count is < 1 or > 8 ||
            outline.Risks is null || outline.Risks.Count > 8)
        {
            throw Rejected();
        }

        var tasks = new List<ImplementationWorkItem>();
        foreach (var item in outline.Tasks)
        {
            if (item is null || !IsTaskId(item.Id) || tasks.Any(t => t.Id == item.Id) || item.DependsOn is null ||
                item.DependsOn.Count > 7 || item.AcceptanceCriteria is null || item.AcceptanceCriteria.Count is < 1 or > 6 ||
                item.DependsOn.Distinct(StringComparer.Ordinal).Count() != item.DependsOn.Count ||

                // Dependencies refer only to earlier tasks: a topological order without cycles or hidden work.
                item.DependsOn.Any(d => !tasks.Any(t => t.Id == d)))
            {
                throw Rejected();
            }

            tasks.Add(new ImplementationWorkItem(item.Id, Text(item.Title, 5, 120), Text(item.Description, 12, 600),
                [.. item.DependsOn], [.. item.AcceptanceCriteria.Select(c => Text(c, 8, 260))]));
        }

        var safe = new ImplementationOutline(Text(outline.Summary, 20, 1800), tasks,
            [.. outline.TestStrategy.Select(s => Text(s, 8, 300))], [.. outline.Risks.Select(r => Text(r, 8, 300))]);
        TaskSourceContract.ValidatePlan(safe);
        return safe;
    }

    public static bool IsTaskId(string? id) => id is { Length: >= 2 and <= 48 } && TaskIdPattern().IsMatch(id);

    /// <summary>Plan text: trimmed, within bounds, and no control characters other than newline and tab.</summary>
    public static bool IsText(string? value, int min, int max) =>
        value?.Trim() is { } text && text.Length >= min && text.Length <= max &&
        !text.Any(c => char.IsControl(c) && c is not ('\n' or '\t'));

    private static string Text(string? value, int min, int max) => IsText(value, min, max) ? value!.Trim() : throw Rejected();

    private static DomainException Rejected() => new(ErrorCode.ModelOutputRejected);

    [GeneratedRegex("^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex TaskIdPattern();
}
