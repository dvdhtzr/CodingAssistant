using System.Globalization;
using System.Text;

namespace CodingAssistant.Domain.Atlas;

/// <summary>
/// What happened when this commit was built, tested and started in containers. Each line is about one part and may hold text
/// the project wrote.
/// </summary>
public sealed record GuideRunResult(DateTimeOffset Utc, bool Passed, IReadOnlyList<string> Lines);

/// <summary>The guide as a Markdown file. Imported names and model sentences are escaped, so they stay plain text.</summary>
public static class GuideDocument
{
    private const int MaxListed = 40;

    public static string Markdown(AtlasImport import, ProjectFacts facts, RunPlan run, ProjectGuide guide, GuideRunResult? result = null)
    {
        var text = new StringBuilder();
        text.Append("# Guide to ").Append(Escape(import.Label)).Append("\n\n")
            .Append(result is null ? "**Not built or run.** This guide describes saved source text only.\n\n"
                : "**Tried in containers.** The result is below. The model wrote its sentences from the saved source text only.\n\n")
            .Append(import.RepositoryUrl is { } repository
                ? "- Project: " + repository + "\n- Commit: `" + import.CommitSha + "`\n"

                // A pinned snapshot has no repository and no commit. Saying so is the point: a guide
                // that printed an empty address would read as a public project that does not exist.
                : "- Pinned snapshot: " + Escape(import.Label) + "\n- Artifact: `" + import.ArtifactSha256 + "`\n")
            .Append("- Files read: ").Append(Number(import.FileCount)).Append("; left out: ").Append(Number(import.ExcludedFiles)).Append('\n')
            .Append("- Written by the local model ").Append(Escape(guide.Model)).Append(" on ")
            .Append(guide.UpdatedUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append(" UTC\n")
            .Append("- Checked by the app: every file and line named in the guide exists in this snapshot. ")
            .Append("Whether a sentence is right was not checked.\n");
        if (guide.Status != ProjectGuideStatus.Completed)
        {
            text.Append("- **This guide is not complete.**\n");
        }

        foreach (var section in guide.Sections)
        {
            Section(text, section);
        }

        if (result is not null)
        {
            Result(text, result);
        }

        Run(text, run, result is not null);
        text.Append("\n## Facts read without a model\n\n");
        foreach (var language in facts.Languages)
        {
            text.Append("- ").Append(Escape(language.Name)).Append(": ").Append(Number(language.Files)).Append(" files, ")
                .Append(Number(language.Lines)).Append(" lines\n");
        }

        Facts(text, "Projects", facts.Projects);
        Facts(text, "Where it starts", facts.EntryPoints);
        Facts(text, "Dependencies", facts.Dependencies);
        Facts(text, "Tests", facts.Tests);
        Facts(text, "Automatic workflows", facts.Automation);
        return text.ToString();
    }

    private static void Section(StringBuilder text, GuideSection section)
    {
        text.Append("\n## ").Append(GuideRules.Heading(section.Kind)).Append("\n\n");
        if (section.Statements.Count == 0)
        {
            text.Append(section.Answered ? "Nothing was found that the app could check.\n" : "The model gave no usable answer for this part.\n");
        }

        foreach (var statement in section.Statements)
        {
            text.Append("- ").Append(Escape(statement.Text)).Append(" (").Append(Place(statement.Path, statement.StartLine, statement.EndLine))
                .Append(")\n");
        }

        if (section.LeftOut > 0)
        {
            text.Append("\nLeft out because the file or lines did not check out: ").Append(Number(section.LeftOut)).Append(".\n");
        }
    }

    private static void Result(StringBuilder text, GuideRunResult result)
    {
        text.Append("\n## What happened in the containers\n\n").Append(result.Passed ? "Every step worked" : "Not every step worked").Append(" on ")
            .Append(result.Utc.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
            .Append(" UTC. The numbers are what the project's own programs reported.\n\n");
        foreach (var line in result.Lines)
        {
            text.Append("- ").Append(Escape(line)).Append('\n');
        }
    }

    private static void Run(StringBuilder text, RunPlan run, bool tried)
    {
        if (run.TotalParts == 0)
        {
            return;
        }

        text.Append(tried ? "\n## How to run it\n\nThe usual commands, read from the files.\n\n"
            : "\n## How it would run\n\nRead from the files. Nothing was started, so this is an expectation.\n\n");
        foreach (var part in run.Parts)
        {
            text.Append("- ").Append(Escape(part.Name)).Append(": ").Append(Escape(part.Tool)).Append(" (")
                .Append(Place(part.Path, part.Line, part.Line)).Append(")\n");
            foreach (var (label, command) in new[] { ("Build", part.Build), ("Test", part.Test), ("Start", part.Start) })
            {
                if (command is not null)
                {
                    text.Append("    - ").Append(label).Append(": ").Append(Escape(command)).Append('\n');
                }
            }

            foreach (var note in part.Notes)
            {
                text.Append("    - ").Append(Escape(note.Text)).Append('\n');
            }
        }

        foreach (var note in run.Notes)
        {
            text.Append("- ").Append(Escape(note.Text)).Append(" (").Append(Place(note.Path, note.Line, note.Line)).Append(")\n");
        }
    }

    private static void Facts(StringBuilder text, string heading, FactList facts)
    {
        if (facts.Total == 0)
        {
            return;
        }

        text.Append("\n### ").Append(heading).Append(" (").Append(Number(facts.Total)).Append(")\n\n");
        foreach (var fact in facts.Items.Take(MaxListed))
        {
            text.Append("- ").Append(Escape(fact.Name)).Append(": ").Append(Escape(fact.Detail)).Append(" (")
                .Append(Place(fact.Path, fact.Line, fact.Line)).Append(")\n");
        }

        if (facts.Total > MaxListed)
        {
            text.Append("- and ").Append(Number(facts.Total - MaxListed)).Append(" more\n");
        }
    }

    private static string Place(string path, int start, int end) => Escape(path) +
        (start == end ? ", line " + Number(start) : ", lines " + Number(start) + " to " + Number(end));

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Backslash-escapes everything Markdown or HTML could act on, so no link, image or tag can appear.</summary>
    internal static string Escape(string value)
    {
        var text = new StringBuilder(value.Length + 8);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsControl(c))
            {
                text.Append(' ');
                continue;
            }

            if (c is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '<' or '>' or '(' or ')' or '#' or '!' or '|' or '~' or '&')
            {
                text.Append('\\');
            }

            // A bare address would still turn into a link in many viewers.
            var address = (c == ':' && i + 1 < value.Length && value[i + 1] == '/') ||
                (c == '.' && i >= 3 && value.AsSpan(i - 3, 3).Equals("www", StringComparison.OrdinalIgnoreCase));
            text.Append(address ? "&#" + ((int)c).ToString(CultureInfo.InvariantCulture) + ";" : c.ToString());
        }

        return text.ToString();
    }
}
