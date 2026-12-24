using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CodingAssistant.Domain.Execution;

namespace CodingAssistant.Infrastructure.Execution.Repositories;

/// <summary>Turns what a project's own programs printed into plain text and test counts. All of it is untrusted.</summary>
internal static class RepositoryOutput
{
    public const int MaxShown = 12_000;
    public const int MaxFailedTests = 20;

    private const RegexOptions Linear = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    private static readonly Regex Colors = new(@"\x1B\[[0-9;?]*[A-Za-z]", Linear);

    private static readonly Regex Summary =
        new(@"Failed:\s+(?<failed>[0-9]{1,7}), Passed:\s+(?<passed>[0-9]{1,7}), Skipped:\s+(?<skipped>[0-9]{1,7}), Total:", Linear);

    private static readonly Regex FailedTest = new(@"^\s+Failed (?<name>[^\s].*?) \[[^\]]+\]\s*$", Linear);

    /// <summary>The end of the output, without colours and control characters. Errors are usually at the end.</summary>
    public static string Shown(string output)
    {
        var text = new StringBuilder();
        foreach (var c in Colors.Replace(output, ""))
        {
            if (c == '\n' || (!char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format))
            {
                text.Append(c);
            }
            else if (c == '\t')
            {
                text.Append(' ');
            }
        }

        var clean = text.ToString().Trim();
        if (clean.Length <= MaxShown)
        {
            return clean;
        }

        var cut = clean[^MaxShown..];
        return "(The beginning was left out.)\n" + cut[(cut.IndexOf('\n') + 1)..];
    }

    /// <summary>The sum of all summaries that <c>dotnet test</c> printed, or null when there is none.</summary>
    public static TestCounts? Counts(string output)
    {
        var all = Summary.Matches(Colors.Replace(output, ""));
        return all.Count == 0 ? null : new TestCounts(Sum(all, "passed"), Sum(all, "failed"), Sum(all, "skipped"));
    }

    public static IReadOnlyList<string> FailedTests(string output) =>
        [.. Shown(output).Split('\n').Select(line => FailedTest.Match(line)).Where(m => m.Success)
            .Select(m => m.Groups["name"].Value).Select(name => name.Length <= 200 ? name : name[..200])
            .Distinct(StringComparer.Ordinal).Take(MaxFailedTests)];

    private static int Sum(MatchCollection all, string group) =>
        all.Take(100).Sum(m => int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture));
}
