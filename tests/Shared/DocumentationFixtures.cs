namespace CodingAssistant.Tests.Shared;

/// <summary>
/// The checked-in documentation pages the tests read. They are written for the tests and are not
/// copies of any published page. Nothing fetches them: they are files beside the tests.
/// </summary>
internal static class DocumentationFixtures
{
    internal const string CsvLibrary = "python-csv-library";
    internal const string TutorialInput = "python-tutorial-input";
    internal const string OutdatedAdvice = "python-outdated-advice";
    internal const string InstructionBearing = "python-instruction-bearing";

    /// <summary>An MDN-shaped page: breadcrumbs, a sidebar, a baseline note and a compatibility table.</summary>
    internal const string ArrayAt = "javascript-array-at";

    /// <summary>A small TypeScript handbook-shaped page for the frozen offline pipeline tests.</summary>
    internal const string TypeScriptMappedTypes = "typescript-mapped-types";

    /// <summary>A small React reference-shaped page for the frozen offline pipeline tests.</summary>
    internal const string ReactUseEffect = "react-use-effect";

    /// <summary>The page as written, with its line endings normalized so a CRLF checkout reads alike.</summary>
    internal static string Page(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "documentation", name + ".html"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
}
