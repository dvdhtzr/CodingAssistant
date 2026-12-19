namespace CodingAssistant.Domain.Engineering;

/// <summary>
/// v1's bounds on a Software Engineer change set (<c>MafSoftwareEngineer.Parse</c>): a 10-1600 character
/// summary, 1-3 complete files with safe unique non-reserved paths and 5-240 character purposes, and at most six
/// verification notes of up to 350 characters. The host re-applies these before saving anything.
/// </summary>
public static class ChangeSetRules
{
    public static EngineeringChangeSet Validate(EngineeringChangeSet? changes)
    {
        if (changes is null || changes.Summary is null || changes.Summary.Trim().Length is < 10 or > 1600 ||
            changes.Files is null || changes.Files.Count is < 1 or > 3 ||
            changes.VerificationNotes is null || changes.VerificationNotes.Count > 6)
        {
            throw Rejected();
        }

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<EngineeringFileChange>();
        foreach (var file in changes.Files)
        {
            if (file is null || file.Purpose is null || file.Purpose.Trim().Length is < 5 or > 240 || file.Content is null)
            {
                throw Rejected();
            }

            var path = SourceRules.IsSafePath(file.Path) ? file.Path : throw Rejected();
            if (!paths.Add(path) || IsReserved(path))
            {
                throw Rejected();
            }

            files.Add(new EngineeringFileChange(path, file.Purpose.Trim(), SourceRules.ValidateSource(path, file.Content)));
        }

        return changes.VerificationNotes.Any(note => string.IsNullOrWhiteSpace(note) || note.Length > 350)
            ? throw Rejected()
            : new EngineeringChangeSet(changes.Summary.Trim(), files, [.. changes.VerificationNotes]);
    }

    /// <summary>Skill files are never written by an engineer.</summary>
    public static bool IsReserved(string path) =>
        path.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith("/SKILL.md", StringComparison.OrdinalIgnoreCase);

    private static DomainException Rejected() => new(ErrorCode.ModelOutputRejected);
}
