namespace CodingAssistant.Domain.Atlas;

/// <summary>What a part of a project is for. The order is the order the owner sees.</summary>
public enum RunPartRole
{
    Web,
    Program,
    Tests,
    Library,
}

/// <summary>Whether a project could be built and run in a container, as far as its saved text shows.</summary>
public enum RunOutlook
{
    /// <summary>No part was found that could be started or tested.</summary>
    NothingFound,

    /// <summary>Every part that could be started or tested has something that stops it.</summary>
    NotYet,

    Partly,
    Possible,
}

/// <summary>
/// Something the owner should know before a run, with the place that shows it. <c>Stops</c> means the part cannot run in
/// a Linux container as it is.
/// </summary>
public sealed record RunNote(bool Stops, string Text, string Path, int Line);

/// <summary>
/// One part of a project. The commands are the usual ones for its kind and are shown to the owner only. They are text:
/// nothing starts them, and a later runner must build its own arguments instead of using them.
/// </summary>
public sealed record RunPart(string Name, RunPartRole Role, string Tool, int Packages, string? Build, string? Test, string? Start,
    int? Port, IReadOnlyList<RunNote> Notes, string Path, int Line)
{
    public bool Stopped => Notes.Any(n => n.Stops);
}

/// <summary>
/// How an imported project would be built, tested and started. It is read from file names and text without a model, so it is
/// an expectation. Only a real run can confirm it. <see cref="TotalParts"/> also counts parts that are not listed.
/// </summary>
public sealed record RunPlan(RunOutlook Outlook, int TotalParts, IReadOnlyList<RunPart> Parts, IReadOnlyList<RunNote> Notes);
